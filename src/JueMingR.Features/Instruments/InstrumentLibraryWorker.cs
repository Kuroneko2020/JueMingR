using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using JueMingR.Platform.Instruments;
using JueMingR.Platform.Settings;

namespace JueMingR.Features.Instruments
{
    public sealed class InstrumentLibraryWorker
    {
        public const int MaximumDocument = InstrumentLibraryCodec.MaximumDocument;
        public const int MaximumSelection = InstrumentLibraryCodec.MaximumEntries;
        // Count each version conservatively, even when sharing events. Grid
        // address + time + index + pitch occupy 24 bytes in this x86 host.
        private const int MaximumEvents = 32 * 1024 * 1024 / 24;
        private const string NoSpace = "曲库音符过多，请删除其他曲目后重试。";
        private sealed class Edit
        {
            internal IInstrumentFile[] Files;
            internal string Id;
            internal string Name;
            internal long Ticket;
        }

        private readonly IInstrumentLibraryStorage storage;
        private readonly object gate = new object();
        private readonly Thread thread;
        private volatile InstrumentLibrarySnapshot current = InstrumentLibrarySnapshot.Empty;
        private Edit request;
        private bool stopping;
        private volatile bool cancelImport;
        private CancellationTokenSource active;
        private string generating;

        // Worker-only data. A single pending write can interrupt generation of
        // the deleted id, but never mutates the published entries on the caller.
        private List<InstrumentEntry> entries = new List<InstrumentEntry>();
        private long completed;
        private bool writable;
        private string identity, message;

        public InstrumentLibraryWorker(IInstrumentLibraryStorage storage)
        {
            this.storage = storage;
            thread = new Thread(Run) { IsBackground = true, Name = "JueMingR.InstrumentLibrary" };
            thread.Start();
        }

        public InstrumentLibrarySnapshot Current => current;
        public long Import(IReadOnlyList<IInstrumentFile> files)
        {
            if (files == null || files.Count == 0 || files.Count > MaximumSelection) return 0;
            // One bounded request contains read capabilities only. Source
            // bytes are read one file at a time by the storage owner.
            var batch = new IInstrumentFile[files.Count];
            for (int i = 0; i < batch.Length; i++) batch[i] = files[i];
            return Submit(new Edit { Files = batch });
        }
        public long Rename(string id, string name) => !InstrumentLibraryCodec.ValidName(name) ? 0 :
            Submit(new Edit { Id = id, Name = name });
        public long Delete(string id) => Submit(new Edit { Id = id });

        private long Submit(Edit edit)
        {
            lock (gate)
            {
                var published = current;
                if (stopping || request != null || !published.Writable ||
                    edit.Files == null && published.Find(edit.Id) == null) return 0;
                edit.Ticket = published.Completed + 1;
                request = edit;
                if (edit.Id != null && edit.Name == null && generating == edit.Id) active.Cancel();
                Monitor.Pulse(gate);
                return edit.Ticket;
            }
        }

        public bool Stop(int milliseconds)
        {
            lock (gate)
            {
                stopping = true;
                active?.Cancel();
                Monitor.Pulse(gate);
            }
            // Never join from a frame callback. Process exit can grant a
            // bounded drain to a write already accepted from the player.
            if (milliseconds > 0 && thread.Join(milliseconds)) return true;
            // A running OS call retains its lease. Drop an unfinished batch
            // between reads rather than committing a partial selection.
            cancelImport = true;
            return false;
        }

        private void Publish() =>
            current = new InstrumentLibrarySnapshot(entries.ToArray(), writable, message, completed);

        private void Run()
        {
            try
            {
                Load();
                Publish();
                while (true)
                {
                    Edit edit;
                    int index = entries.FindIndex(e => e.Pending);
                    lock (gate)
                    {
                        while (request == null && !stopping && index < 0) Monitor.Wait(gate);
                        edit = request;
                        if (edit == null)
                        {
                            if (stopping) return;
                            generating = entries[index].Id;
                            active = new CancellationTokenSource();
                        }
                    }
                    if (edit != null)
                    {
                        Apply(edit);
                        lock (gate)
                        {
                            completed = edit.Ticket;
                            request = null;
                            Publish();
                        }
                    }
                    else Generate(index);
                }
            }
            catch (Exception)
            {
                lock (gate)
                {
                    writable = false;
                    message = "曲库处理失败，已停止写入。请退出游戏后检查曲库文件。";
                    if (request != null) completed = request.Ticket;
                    for (int i = 0; i < entries.Count; i++)
                        if (entries[i].Pending) entries[i] = entries[i].Complete(null, "生成已中断。");
                    Publish();
                }
            }
            finally { storage.Dispose(); }
        }

        private void Load()
        {
            var primary = storage.Read();
            if (primary.Status == PreferenceReadStatus.Busy)
            { message = "曲库正被其他程序使用。"; return; }
            try
            {
                if (primary.Status == PreferenceReadStatus.Loaded) entries = InstrumentLibraryCodec.Decode(primary.Contents);
                else if (primary.Status != PreferenceReadStatus.Missing)
                { message = "无法读取曲库，请退出游戏后检查曲库文件。"; return; }
            }
            catch (FormatException e) { message = e.Message; return; }
            catch (Exception) { message = "曲库文件已损坏，已保留原文件。"; return; }

            // Never promote a backup implicitly, or rotate a damaged backup
            // away. A good primary can still be played while protected.
            try
            {
                var backup = storage.ReadBackup();
                if (backup.Status == PreferenceReadStatus.Loaded && primary.Status == PreferenceReadStatus.Loaded)
                    InstrumentLibraryCodec.Decode(backup.Contents);
                else if (backup.Status != PreferenceReadStatus.Missing)
                { message = "无法读取曲库备份，已停止写入。"; return; }
            }
            catch (Exception) { message = "无法识别曲库备份，已停止写入。"; return; }
            identity = primary.Identity;
            writable = true;
        }

        private static bool Duplicate(List<InstrumentEntry> candidate, byte[] source)
        {
            // Compare equal-sized copies directly. Framework's enumerable
            // SequenceEqual would walk each byte through an enumerator.
            foreach (var entry in candidate)
            {
                if (entry.Source.Length != source.Length) continue;
                int i = 0;
                while (i < source.Length && entry.Source[i] == source[i]) i++;
                if (i == source.Length) return true;
            }
            return false;
        }

        private static string AddSource(IInstrumentFile file, List<InstrumentEntry> candidate, int position, ref int remaining)
        {
            if (candidate.Count == InstrumentLibraryCodec.MaximumEntries) return "曲库最多保存 64 首。";
            byte[] source;
            string name;
            try { source = file.Read(InstrumentSong.MaximumBytes, out name); }
            catch (FormatException e) { return e.Message; }
            catch (Exception) { return "未能读取文件，请重新选择。"; }
            if (source == null || source.Length > InstrumentSong.MaximumBytes) return "未能读取所选乐谱。";
            if (Duplicate(candidate, source)) return "曲库中已有相同乐谱。";
            if (source.Length > remaining) return "曲库文件合计不能超过 8 MiB。";

            // Only probe the title before committing. Full validation and all
            // versions share Generate's cancellable parse after publication.
            string title = InstrumentSong.ReadName(source) ?? InstrumentLibraryCodec.InitialName(name);
            candidate.Insert(position, new InstrumentEntry(Guid.NewGuid().ToString("N"), title, source));
            remaining -= source.Length;
            return null;
        }

        private void Apply(Edit edit)
        {
            var candidate = new List<InstrumentEntry>(entries);
            string notice = null;
            if (edit.Files != null)
            {
                int remaining = InstrumentLibraryCodec.MaximumSources - entries.Sum(e => e.Source.Length);
                int added = 0;
                for (int i = 0; i < edit.Files.Length && !cancelImport; i++)
                {
                    string reason = AddSource(edit.Files[i], candidate, added, ref remaining);
                    if (reason == null) added++;
                    else if (notice == null) notice = edit.Files.Length == 1 ? reason : "第 " + (i + 1) + " 份未导入，" + reason;
                }
                if (cancelImport) { message = "导入已取消。"; return; }
                if (edit.Files.Length > 1)
                    notice = "已导入 " + added + " 份乐谱" +
                        (notice == null ? "。" : "，跳过 " + (edit.Files.Length - added) + " 份。" + notice);
                if (added == 0) { message = notice; return; }
            }
            else
            {
                int index = candidate.FindIndex(e => e.Id == edit.Id);
                if (index < 0) { message = "曲目已不存在。"; return; }
                if (edit.Name != null)
                {
                    if (candidate[index].Name == edit.Name) { message = null; return; }
                    candidate[index] = candidate[index].Rename(edit.Name);
                }
                else
                {
                    candidate.RemoveAt(index);
                    for (int i = 0; i < candidate.Count; i++)
                    {
                        var e = candidate[i];
                        if (e.Status == NoSpace) candidate[i] = new InstrumentEntry(e.Id, e.Name, e.Source);
                    }
                }
            }

            var write = storage.Write(identity, InstrumentLibraryCodec.Encode(candidate));
            if (write.Status != PreferenceWriteStatus.Saved)
            {
                writable = false;
                message = write.CommitUnconfirmed ? "无法确认曲库是否已保存，已停止写入。" :
                    write.Status == PreferenceWriteStatus.Conflict ? "曲库文件已在外部更改，已停止写入。" :
                    "曲库保存失败，本次修改未生效。";
                return;
            }
            entries = candidate;
            identity = write.Identity;
            message = notice;
        }

        private void Generate(int index)
        {
            var source = entries[index];
            entries[index] = new InstrumentEntry(source.Id, source.Name, source.Source, "正在生成");
            Publish();
            InstrumentEntry result;
            try
            {
                var song = InstrumentSong.Parse(source.Source, active.Token);
                int total = EventCount(song);
                foreach (var entry in entries) total += EventCount(entry.Song);
                result = total > MaximumEvents ? source.Complete(null, NoSpace) : source.Complete(song, null);
            }
            catch (OperationCanceledException) { result = source; }
            catch (FormatException e) { result = source.Complete(null, e.Message); }
            catch (Exception) { result = source.Complete(null, "无法生成演奏版本。"); }

            lock (gate)
            {
                // A successful parse may have raced cancellation after its last
                // token check. A cancelled publication must not resurrect the
                // entry, even if the delete subsequently fails to commit.
                bool cancelled = active.IsCancellationRequested;
                active.Dispose();
                active = null;
                generating = null;
                entries[index] = cancelled ? source : result;
                if (!cancelled) Publish();
            }
        }

        private static int EventCount(InstrumentSong song)
        {
            int count = 0;
            if (song != null)
                foreach (var version in song.Versions) count += version.Events.Count;
            return count;
        }
    }
}
