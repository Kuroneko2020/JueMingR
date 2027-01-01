using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using JueMingR.Features.Instruments;
using JueMingR.Infrastructure.Instruments;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeInstrumentLibraryChecks
    {
        // One isolated event with its release and track end. No song asset or
        // external music enters the fixture. Nothing here dispatches a note.
        internal static readonly byte[] Sample = {
            77,84,104,100, 0,0,0,6, 0,0,0,1,0,96, 77,84,114,107, 0,0,0,12,
            0,144,60,60, 96,128,60,0, 0,255,47,0
        };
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
            string path = Path.Combine(root, "测试.mid");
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
                    Call(library, "ImportSelected", new WindowsMidiFile(path));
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
                    Call(library, "ImportSelected", new WindowsMidiFile(path));
                    Require(parsed.WaitOne(8000), "reimport accepted");
                    wait();
                    var song = worker.Current.Entries.Single();
                    Require(song.Id != pending.Id && (bool)Call(library, "Rename", song.Id, "改名"),
                        "new source id, rename accepted during generation");
                    release.Set();
                    wait();
                    var published = worker.Current.Entries.Single();
                    Require(published.Name == "改名" && published.Song?.Versions.Count == 8,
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
            NativeInstrumentRoutingChecks.Run(context);
            NativeInstrumentPanelChecks.Run(context);
            CheckRecovery(root, path);
        }

        private static InstrumentLibraryWorker Open(string root)
        {
            var worker = new InstrumentLibraryWorker(new InstrumentLibraryStorage(root, InstrumentLibraryWorker.MaximumDocument));
            NativeQuickItemChecks.Until(() => worker.Current != InstrumentLibrarySnapshot.Empty);
            return worker;
        }

        private static void CheckRecovery(string root, string path)
        {
            string archive = Path.Combine(root, "JueMingRData", "instruments", "library.jmil");
            var worker = Open(root);
            string id;
            try
            {
                long ticket = worker.Import(new WindowsMidiFile(path));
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
                var bad = Path.Combine(root, "损坏.midi");
                File.WriteAllBytes(bad, Sample.Take(22).ToArray());
                long ticket = worker.Import(new WindowsMidiFile(bad));
                NativeQuickItemChecks.Until(() => worker.Current.Completed == ticket &&
                    worker.Current.Entries[0].Status?.Contains("MIDI") == true);
                Require(worker.Current.Entries[0].Song == null && worker.Current.Find(id).Song != null,
                    "truncated track fails alone");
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
                Require(!worker.Current.Writable && worker.Import(new WindowsMidiFile(path)) == 0,
                    "a corrupt archive cannot be replaced by defaults");
            }
            finally { Require(worker.Stop(8000), "protected storage owner closes"); }
        }
    }
}
