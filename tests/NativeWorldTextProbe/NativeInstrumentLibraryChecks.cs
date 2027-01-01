using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using JueMingR.Features.Instruments;
using JueMingR.Infrastructure.Instruments;
using JueMingR.Platform.Instruments;
using Microsoft.Xna.Framework.Input;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeInstrumentLibraryChecks
    {
        // One isolated event. No external music or note dispatch.
        internal static readonly byte[] Sample = Encoding.UTF8.GetBytes("曲名=测试\n类型=旋律\n1 - 0 0 |");
        private static IInstrumentFile[] Files(params string[] paths) =>
            Array.ConvertAll(paths, path => (IInstrumentFile)new WindowsInstrumentFile(path));
        private static ManualResetEvent parsed, release;
        private static int parses;

        // Delay only publication, after the real parser has returned, to test
        // deletion past the parser's last cooperative cancellation check.
        private static void HoldResult()
        {
            Interlocked.Increment(ref parses);
            parsed.Set();
            if (!release.WaitOne(8000)) throw new TimeoutException();
        }

        internal static void Run(object context)
        {
            var library = Get(context, "InstrumentLibrary");
            var root = Path.Combine(Terraria.Program.SavePath, "instrument-library-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "文件名.TXT");
            File.WriteAllBytes(path, Sample);
            for (int i = 0; i < 120; i++) Call(library, "Poll");
            Require(GetOptional(library, "worker") == null, "cold instrument library does not open storage or create a worker");
            Call(library, "Open");
            Action wait = () => NativeQuickItemChecks.Until(() =>
            {
                Call(library, "Poll");
                return (bool)Get(library, "CanEdit");
            });
            wait();
            var worker = (InstrumentLibraryWorker)Get(library, "worker");
            Require(worker.Current.Entries.Count == 0, "isolated library starts empty");
            var hook = new Harmony("JueMingR.Tests.InstrumentResult");
            var target = typeof(InstrumentSong).GetMethod("Parse");
            var barrier = typeof(NativeInstrumentLibraryChecks).GetMethod(nameof(HoldResult), BindingFlags.NonPublic | BindingFlags.Static);
            parses = 0;
            using (parsed = new ManualResetEvent(false))
            using (release = new ManualResetEvent(false))
            {
                try
                {
                    hook.Patch(target, postfix: new HarmonyMethod(barrier));
                    Call(library, "ImportSelected", (object)Files(path));
                    Require(parsed.WaitOne(8000), "the real parser finishes before delayed publication");
                    wait();
                    var pending = worker.Current.Entries.Single();
                    Require(pending.Name == "测试" && pending.Song == null && !(bool)Call(library, "Start", pending.Id),
                        "the unpublished song cannot start");
                    Require((bool)Call(library, "Delete", pending.Id), "delete an in-flight song");
                    release.Set();
                    wait();
                    Require(worker.Current.Entries.Count == 0 && !(bool)Call(library, "Start", pending.Id),
                        "late successful generation cannot restore a deleted entry");

                    parsed.Reset();
                    release.Reset();
                    Call(library, "ImportSelected", (object)Files(path));
                    Require(parsed.WaitOne(8000), "reimport accepted");
                    wait();
                    var song = worker.Current.Entries.Single();
                    Require(song.Id != pending.Id && (bool)Call(library, "Rename", song.Id, "改名"),
                        "new source id, rename accepted during generation");
                    release.Set();
                    wait();
                    var published = worker.Current.Entries.Single();
                    Require(published.Name == "改名" && published.Song?.Name == "测试" && published.Song.Versions.Count == 8,
                        "rename and background generation both survive");
                    for (int i = 0; i < 120; i++) { Call(library, "Open"); Call(library, "Poll"); }
                    Require(parses == 2 && ReferenceEquals(published, worker.Current.Entries.Single()),
                        "stable reopen reuses the immutable result, one real parse per import");
                    bool inventory = Terraria.Main.playerInventory;
                    try
                    {
                        Terraria.Main.playerInventory = true;
                        Require(published.CanPlay && !(bool)Call(library, "Start", published.Id) &&
                            ((string)Get(library, "Message")).Contains("背包") && Terraria.Main.playerInventory &&
                            !(bool)Get(Get(library, "Player"), "Visible"), "no invisible queued use behind a native inventory");
                        Terraria.Main.playerInventory = false;
                        Call(library, "Poll");
                        Require(!((string)GetOptional(library, "Message") ?? "").Contains("关闭背包"),
                            "the start refusal retires with the native overlay");
                    }
                    finally { Terraria.Main.playerInventory = inventory; }
                    Require((bool)Call(library, "Delete", published.Id), "delete the ready song");
                    wait();
                }
                finally
                {
                    release.Set();
                    hook.Unpatch(target, HarmonyPatchType.All, hook.Id);
                }
            }
            Require(File.ReadAllBytes(path).SequenceEqual(Sample), "rename and delete never modify the selected original");
            CheckLateSelection(library, path);
            NativeInstrumentRoutingChecks.Run(context);
            NativeInstrumentPanelChecks.Run(context);
            CheckRecovery(root, path);
            CheckCapacity(Path.Combine(root, "capacity"), path);
            CheckEventCapacity(Path.Combine(root, "events"));
            CheckStop(Path.Combine(root, "stop"), path);
        }

        // Stand in for the native dialog only. A late selected result can
        // race RequestClose, so the real session check must still reject it.
        private sealed class LateDialog : IInstrumentFileDialog
        {
            internal Guid Id;
            internal long Session;
            internal IInstrumentFile[] Files;
            internal bool CloseRequested;
            public bool TryShow(Guid request, IntPtr owner, long generation)
            { Id = request; Session = generation; CloseRequested = false; return true; }
            public void RequestClose(Guid request) { CloseRequested = request == Id; }
            public void BeginStop() { }
            public bool TryTake(out Guid request, out long generation, out IReadOnlyList<IInstrumentFile> files, out string error)
            { request = Id; generation = Session; files = Files; error = null; return true; }
        }

        private static void CheckLateSelection(object library, string path)
        {
            var late = new LateDialog { Files = Files(path, path) };
            var prior = GetOptional(library, "dialog");
            var worker = (InstrumentLibraryWorker)Get(library, "worker");
            var input = Get(library, "Input");
            var world = Terraria.Main.ActiveWorldFileData;
            var player = Terraria.Main.LocalPlayer;
            long completed = worker.Current.Completed;
            void Neutral()
            {
                NativeQuickItemChecks.Sample(input, Array.Empty<Keys>());
                NativeQuickItemChecks.Sample(input, Array.Empty<Keys>());
            }
            void Show()
            {
                Neutral();
                Call(library, "Import");
                Require(late.Id != Guid.Empty && (Guid)Get(library, "selection") == late.Id &&
                    Get(input, "ExternalModalState").ToString() == "ModalOwned", "the real host acquires a picker lease");
            }
            try
            {
                Set(library, "dialog", late);
                Show();
                // PollOwners precedes Runtime.Update. The same character can
                // already be in another world with no generation change yet.
                Terraria.Main.ActiveWorldFileData = new Terraria.IO.WorldFileData(world.Path, world.IsCloudSave)
                { UniqueId = Guid.NewGuid() };
                Require(ReferenceEquals(player, Terraria.Main.LocalPlayer) && (bool)Get(library, "Available") &&
                    (long)Get(library, "session") == late.Session, "the active player and previous generation still match");
                Call(library, "Poll");
                Require((Guid)Get(library, "selection") == Guid.Empty && !(bool)Get(library, "Saving") &&
                    worker.Current.Completed == completed && Get(input, "ExternalModalState").ToString() == "AwaitFocusedNeutral",
                    "early world replacement rejects a matching receipt but returns the modal lease");
                Call(library, "OnSessionEnded");
                Terraria.Main.ActiveWorldFileData = world;
                Call(library, "OnSessionStarted");
                Show();
                Call(library, "OnSessionEnded");
                Call(library, "OnSessionStarted");
                Call(library, "Poll");
                Require(late.CloseRequested && (Guid)Get(library, "selection") == Guid.Empty &&
                    !(bool)Get(library, "Saving") && worker.Current.Completed == completed,
                    "session exit closes a live selection and its late receipt cannot enqueue an import");
                Show();
                Call(library, "Poll");
                // Once accepted, a batch is owned by the installed library.
                Call(library, "OnSessionEnded");
                Call(library, "OnSessionStarted");
                NativeQuickItemChecks.Until(() => { Call(library, "Poll"); return !(bool)Get(library, "Saving"); });
                Require(worker.Current.Completed == completed + 1 && worker.Current.Entries.Count == 1 &&
                    (bool)Call(library, "Delete", worker.Current.Entries[0].Id), "a confirmed selection survives later turnover");
                NativeQuickItemChecks.Until(() => { Call(library, "Poll"); return !(bool)Get(library, "Saving"); });
            }
            finally
            {
                Terraria.Main.ActiveWorldFileData = world;
                if ((Guid)Get(library, "selection") != Guid.Empty) Call(input, "ReturnExternalModal", late.Id);
                Set(library, "dialog", prior);
                Set(library, "selection", Guid.Empty);
                Neutral();
            }
        }

        private static InstrumentLibraryWorker Open(string root)
        {
            var worker = new InstrumentLibraryWorker(new InstrumentLibraryStorage(root, InstrumentLibraryWorker.MaximumDocument));
            NativeQuickItemChecks.Until(() => worker.Current != InstrumentLibrarySnapshot.Empty);
            return worker;
        }

        private static void CheckBatch(string root, string path, string archive, string id, InstrumentLibraryWorker worker)
        {
            string bad = Path.Combine(root, "损坏.txt"), empty = Path.Combine(root, "空.txt"),
                invalid = Path.Combine(root, "乱码.txt"), wrong = Path.Combine(root, "无效.mid"),
                good = Path.Combine(root, "最后.txt"), missing = Path.Combine(root, "缺失.txt");
            File.WriteAllText(bad, "曲名=坏谱\n类型=旋律\n1 0 0 |");
            File.WriteAllBytes(empty, Array.Empty<byte>());
            File.WriteAllBytes(invalid, new byte[] { 0xff });
            File.WriteAllBytes(wrong, Sample.Concat(new byte[] { 10 }).ToArray());
            File.WriteAllText(good, "曲名=末尾\n类型=指法\n乐器=竖琴\n2 - 0 0 |");
            var before = File.ReadAllBytes(archive);
            long ticket = worker.Import(Files(bad, wrong, empty, missing, invalid, path, good, good));
            NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket && worker.Current.Entries.All(e => !e.Pending));
            var list = worker.Current.Entries;
            Require(list.Count == 5 && list[0].Name == "坏谱" && list[0].Status.Contains("3") && !list[0].CanPlay &&
                list[1].Name == "空" && list[1].Song == null && list[2].Name == "乱码" && list[2].Song == null &&
                list[3].Name == "末尾" && list[3].CanPlay && list[4].Id == id && list[4].CanPlay &&
                worker.Current.Message.Contains("导入 4") && worker.Current.Message.Contains("跳过 4") &&
                worker.Current.Message.Contains("第 2") && worker.Current.Message.Contains(".txt"),
                "ordered mixed batch preserves each parse error, skips non-TXT, missing and duplicate inputs, reaches the valid tail");
            Require(File.ReadAllBytes(archive + ".bak").SequenceEqual(before),
                "one mixed import rotates exactly one previously committed generation");

            ticket = worker.Import(Files(path));
            NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket);
            Require(worker.Current.Message.Contains("相同") && File.ReadAllBytes(archive + ".bak").SequenceEqual(before),
                "an entirely rejected selection does not write or rotate a backup");
        }

        private static void CheckCapacity(string root, string path)
        {
            var worker = Open(root);
            try
            {
                var paths = new string[64];
                for (int i = 0; i < paths.Length; i++)
                {
                    paths[i] = Path.Combine(root, i + ".txt");
                    File.WriteAllText(paths[i], "曲名=样本" + i + "\n类型=旋律\n1 - 0 0 |");
                }
                Require(worker.Import(Files(paths.Concat(new[] { path }).ToArray())) == 0,
                    "excess selection is rejected as a whole before queuing any work");
                long ticket = worker.Import(Files(paths));
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket && worker.Current.Entries.All(e => !e.Pending));
                Require(worker.Current.Entries.Count == 64 && worker.Current.Entries.All(e => e.CanPlay),
                    "one maximum-size selection publishes all 64 valid small scores");
                ticket = worker.Import(Files(path));
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket);
                Require(worker.Current.Message.Contains("64") && worker.Current.Entries.Count == 64 &&
                    !File.Exists(Path.Combine(root, "JueMingRData", "instruments", "scores.jmis.bak")),
                    "a full library does not rotate the single batch write or lose a song");
            }
            finally { Require(worker.Stop(8000), "capacity fixture closes"); }
        }

        private static void CheckEventCapacity(string root)
        {
            var worker = Open(root);
            try
            {
                // Seven generic scores yield 7 * 3 * 65,536 events. A solo
                // adds 21,845 to fill exactly floor(32 MiB / 24 bytes).
                var paths = new string[9];
                string bar = "1 1 1 1 |";
                string repeated = string.Concat(Enumerable.Repeat(bar, 65536 / 4));
                for (int i = 0; i < paths.Length; i++)
                {
                    paths[i] = Path.Combine(root, i + ".txt");
                    string body = i < 7 ? "类型=旋律\n" + repeated :
                        "类型=指法\n乐器=竖琴\n" + (i == 7 ? repeated.Substring(0, bar.Length * 5461) : "") + "1 0 0 0 |";
                    File.WriteAllText(paths[i], "曲名=计数" + i + "\n速度=400\n每拍格数=4\n拍号=1/4\n" + body);
                }
                long ticket = worker.Import(Files(paths));
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket && worker.Current.Entries.All(e => !e.Pending));
                var entries = worker.Current.Entries;
                Require(entries.Count == 9 && entries.Take(8).All(e => e.CanPlay) &&
                    entries.Take(8).SelectMany(e => e.Song.Versions).Sum(v => v.Events.Count) == 1398101 &&
                    !entries[8].CanPlay && entries[8].Status.Contains("删除"), "one event past the budget blocks only that score");
                ticket = worker.Delete(entries[7].Id);
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket && worker.Current.Entries.All(e => !e.Pending));
                Require(worker.Current.Find(entries[7].Id) == null && worker.Current.Find(entries[8].Id).CanPlay &&
                    ReferenceEquals(entries[0], worker.Current.Entries[0]), "deletion retries the blocked score without rebuilding ready songs");
            }
            finally { Require(worker.Stop(8000), "event capacity fixture closes"); }
        }

        private sealed class SlowSource : IInstrumentFile
        {
            internal ManualResetEvent Reading, Release;
            internal int Reads;
            public byte[] Read(int maximumBytes, out string name)
            {
                Reads++;
                Reading.Set();
                if (!Release.WaitOne(8000)) throw new TimeoutException();
                name = "等待";
                return Array.Empty<byte>();
            }
        }

        private static void CheckStop(string root, string path)
        {
            using (var reading = new ManualResetEvent(false))
            using (var releaseRead = new ManualResetEvent(false))
            {
                // Stall one source, leaving the real first entry staged and
                // another read queued, then simulate nonblocking host shutdown.
                var worker = Open(root);
                var slow = new SlowSource { Reading = reading, Release = releaseRead };
                try
                {
                    Require(worker.Import(new IInstrumentFile[] { new WindowsInstrumentFile(path), slow, slow }) != 0 &&
                        reading.WaitOne(8000) && worker.Current.Entries.Count == 0 && worker.Import(Files(path)) == 0,
                        "an active batch owns the only edit slot and does not expose staged entries");
                    worker.Stop(0);
                }
                finally { releaseRead.Set(); Require(worker.Stop(8000), "interrupted import worker returns its lease"); }
                Require(slow.Reads == 1 && worker.Current.Entries.Count == 0 && worker.Import(Files(path)) == 0 &&
                    !File.Exists(Path.Combine(root, "JueMingRData", "instruments", "scores.jmis")),
                    "stop cancels later reads and never commits an import prefix");
            }
        }

        private static void CheckRecovery(string root, string path)
        {
            string folder = Path.Combine(root, "JueMingRData", "instruments");
            Directory.CreateDirectory(folder);
            string archive = Path.Combine(folder, "scores.jmis");
            string old = Path.Combine(folder, "library.jmil");
            var untouched = new byte[] { 1, 2, 3 };
            File.WriteAllBytes(old, untouched);
            File.WriteAllBytes(old + ".tmp", untouched);
            var worker = Open(root);
            string id;
            try
            {
                Require(worker.Current.Writable && worker.Current.Entries.Count == 0 && !File.Exists(old + ".lock"),
                    "retired library and its recovery files do not participate in score startup");
                long ticket = worker.Import(Files(path));
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket && worker.Current.Entries.Single().Song != null);
                id = worker.Current.Entries.Single().Id;
                var last = File.ReadAllBytes(archive);
                ticket = worker.Rename(id, "保留");
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket);
                Require(File.ReadAllBytes(archive + ".bak").SequenceEqual(last), "previous committed generation retained byte for byte");
            }
            finally { Require(worker.Stop(8000), "initial storage owner closes"); }

            worker = Open(root);
            try
            {
                NativeQuickItemChecks.Until(() => worker.Current.Find(id)?.Song != null);
                Require(worker.Current.Find(id).Name == "保留", "source, id and display name survive a cold reopen");
                CheckBatch(root, path, archive, id, worker);
            }
            finally { Require(worker.Stop(8000), "mixed batch storage owner closes"); }

            worker = Open(root);
            try
            {
                NativeQuickItemChecks.Until(() => worker.Current.Entries.All(e => !e.Pending));
                var batch = worker.Current.Entries;
                Require(worker.Current.Writable && batch.Count == 5 && batch[0].Status.Contains("3") &&
                    batch[1].Song == null && batch[2].Song == null && batch[3].CanPlay && worker.Current.Find(id).Name == "保留",
                    "invalid, empty and non-UTF8 scores survive cold reopen as individual errors");
                long ticket = worker.Delete(batch[0].Id);
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket);
                string fixedPath = Path.Combine(root, "损坏.txt");
                File.WriteAllText(fixedPath, "曲名=修好\n类型=旋律\n1 0 0 0 |");
                ticket = worker.Import(Files(fixedPath));
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket && worker.Current.Entries[0].CanPlay);
                Require(worker.Current.Find(batch[0].Id) == null && worker.Current.Entries[0].Name == "修好",
                    "manual deletion and reimport of the corrected file gives a new identity");
                var changed = new byte[] { 1, 2, 3 };
                File.WriteAllBytes(archive, changed);
                ticket = worker.Delete(id);
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket);
                Require(!worker.Current.Writable && worker.Current.Find(id) != null && File.ReadAllBytes(archive).SequenceEqual(changed),
                    "external change protects storage and leaves the last complete list available");
            }
            finally { Require(worker.Stop(8000), "reopened storage owner closes"); }

            worker = Open(root);
            try
            {
                Require(!worker.Current.Writable && worker.Import(Files(path)) == 0,
                    "a corrupt archive cannot be replaced by defaults");
            }
            finally { Require(worker.Stop(8000), "protected storage owner closes"); }
            Require(File.ReadAllBytes(old).SequenceEqual(untouched) && File.ReadAllBytes(old + ".tmp").SequenceEqual(untouched) &&
                !File.Exists(old + ".lock") && !File.Exists(old + ".bak"), "retired generations stay untouched");
        }
    }
}
