using System;
using System.Collections.Generic;
using JueMingR.Features.Instruments;
using JueMingR.Infrastructure.Instruments;
using JueMingR.Platform.Instruments;
using JueMingR.Platform.Runtime;
using JueMingR.TerrariaHost.Tools;
using Terraria;

namespace JueMingR.TerrariaHost.Instruments
{
    internal sealed class HostInstrumentLibrary : IRuntimeFeature
    {
        internal const string ActionId = "instruments.library";
        internal readonly HostInstrumentPlayer Player;
        private readonly HostTools tools;
        private readonly string gameDirectory;
        private IInstrumentFileDialog dialog;
        private Guid selection;
        private long session;
        private InstrumentLibraryWorker worker;
        private InstrumentLibrarySnapshot snapshot = InstrumentLibrarySnapshot.Empty;
        private long pending;
        private string deleting, feedback, playbackBlock;
        private bool failed, stopping;

        internal HostInstrumentLibrary(string gameDirectory, HostTools tools)
        {
            this.gameDirectory = gameDirectory;
            this.tools = tools;
            Player = new HostInstrumentPlayer(tools);
            AppDomain.CurrentDomain.ProcessExit += OnExit;
        }

        public bool Enabled => Player.Visible;
        internal Input.HostInputState Input => tools.Input;
        internal bool Available => !failed && !stopping && tools.Player != null;
        internal bool CanEdit => Available && snapshot.Writable && pending == 0 && selection == Guid.Empty;
        internal bool Saving => pending != 0;
        internal bool CanImport => CanEdit && !tools.Input.ExternalModalBusy && MatchesImportSession();
        internal long Revision { get; private set; }
        internal string Message => failed ? "曲库暂时不可用。" : playbackBlock ?? feedback ?? snapshot.Message;
        internal IReadOnlyList<InstrumentEntry> Entries => snapshot.Entries;
        internal InstrumentEntry Find(string id) => snapshot.Find(id);

        // The installed library survives closing F5 and changing worlds.
        // Playback and any unaccepted native selection belong to one session.
        internal void Open()
        {
            if (!Available || worker != null) return;
            worker = new InstrumentLibraryWorker(new InstrumentLibraryStorage(gameDirectory, InstrumentLibraryWorker.MaximumDocument));
        }

        private void Notify(string message)
        {
            playbackBlock = null;
            feedback = message;
            Revision++;
        }

        // PollOwners can collect a dialog result before Runtime notices a
        // changed world or socket. Both ends must match the retained human
        // session, even while its generation number is still unchanged.
        private bool MatchesImportSession()
        {
            var player = tools.Player;
            return tools.MatchesRetainedSession(player) && tools.Items.World.OwnsSessionPlayer(player);
        }

        internal void Import()
        {
            if (!CanImport) return;
            if (dialog == null) dialog = new WindowsInstrumentFileDialog(InstrumentLibraryWorker.MaximumSelection);
            var id = Guid.NewGuid();
            if (!tools.Input.TryAcquireExternalModal(id)) return;
            selection = id;
            try
            {
                var owner = tools.Input.CaptureGameWindow();
                if (owner != IntPtr.Zero && dialog.TryShow(id, owner, session))
                {
                    Notify("请选择 TXT 乐谱，可多选。");
                    return;
                }
            }
            catch (Exception) { }
            tools.Input.ReturnExternalModal(id);
            selection = Guid.Empty;
            Notify("暂时无法打开文件窗口，请重试。");
        }

        private void PumpSelection()
        {
            if (!dialog.TryTake(out var id, out long generation, out var files, out string error)) return;
            tools.Input.ReturnExternalModal(id);
            if (id != selection) return;
            selection = Guid.Empty;
            Notify(null);
            if (generation != session || !Available || !MatchesImportSession()) return;
            if (error != null) Notify(error);
            else if (files != null) ImportSelected(files);
        }

        private void ImportSelected(IReadOnlyList<IInstrumentFile> files)
        {
            // The input lease now waits for neutral controls. It need not
            // block a background read of an already accepted selection.
            if (!CanEdit) return;
            pending = worker.Import(files);
            Notify(pending == 0 ? "未能开始导入，请重试。" : "正在导入曲目。");
        }

        internal bool Rename(string id, string name)
        {
            if (!CanEdit || Find(id) == null) return false;
            pending = worker.Rename(id, name?.Trim());
            Notify(pending == 0 ? "请输入 1 至 40 个字符的单行曲名。" : "正在保存曲名。");
            return pending != 0;
        }

        internal bool Delete(string id)
        {
            if (!CanEdit || Find(id) == null) return false;
            if (Player.SongId == id) Player.Stop();
            pending = worker.Delete(id);
            if (pending == 0) return false;
            deleting = id;
            Notify("正在删除曲目。");
            return true;
        }

        // Native overlays hide the play bar. Do not queue attacks behind
        // them or close the player's own inventory on their behalf.
        internal static string NativePlaybackBlock =>
            Main.playerInventory ? "请先关闭背包，再开始演奏。" :
            Main.drawingPlayerChat || Main.editChest || Main.editSign || Main.clothesWindow || Main.hairWindow ||
            !string.IsNullOrEmpty(Main.npcChatText) ? "请先关闭原版窗口，再开始演奏。" : null;

        internal bool Start(string id)
        {
            if (!Available || id == deleting || selection != Guid.Empty) return false;
            var entry = Find(id);
            if (entry?.Song == null) return false;
            if (!entry.CanPlay) { Notify("没有适合这首曲目的乐器。"); return false; }
            // Playback status never overwrites an accepted edit's feedback.
            // Retire it as soon as the native overlay leaves.
            playbackBlock = NativePlaybackBlock;
            if (playbackBlock != null) { Revision++; return false; }
            if (!Saving && feedback != null) Notify(null);
            if (Player.Start(id, entry.Name, entry.Song)) return true;
            Notify("暂时无法开始演奏。");
            return false;
        }

        internal void Poll()
        {
            if (playbackBlock != null && playbackBlock != NativePlaybackBlock)
            { playbackBlock = null; Revision++; }
            if (selection != Guid.Empty) PumpSelection();
            var next = worker?.Current;
            if (next != null && next != snapshot)
            {
                snapshot = next;
                Revision++;
                if (pending != 0 && next.Completed == pending)
                {
                    pending = 0;
                    deleting = feedback = null;
                    if (Player.Visible)
                    {
                        var entry = Find(Player.SongId);
                        if (entry == null) Player.Stop();
                        else Player.Rename(entry.Name);
                    }
                }
            }
            Player.Poll();
        }

        public void OnSessionStarted() { session++; }
        public void OnSessionEnded()
        {
            session++;
            Player.Stop();
            if (selection != Guid.Empty) dialog.RequestClose(selection);
        }

        public void Update(ulong updateTick) { } // Poll is also reached in menus and while play is paused.

        public void FailClosed()
        {
            failed = true;
            Player.Stop();
            worker?.Stop(0);
            dialog?.BeginStop();
            if (selection != Guid.Empty) tools.Input.ReturnExternalModal(selection);
            selection = Guid.Empty;
            Revision++;
        }

        private void OnExit(object sender, EventArgs args)
        {
            stopping = true;
            AppDomain.CurrentDomain.ProcessExit -= OnExit;
            dialog?.BeginStop();
            worker?.Stop(750);
        }
    }
}
