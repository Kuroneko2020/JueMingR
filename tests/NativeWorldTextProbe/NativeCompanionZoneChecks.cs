using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Terraria;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    // Exercise the installed Host types and real leased worker. Only this
    // probe's disposable world UUIDs and detached socket are used.
    internal static class NativeCompanionZoneChecks
    {
        internal static void Run(object host)
        {
            var assembly = host.GetType().Assembly;
            var zones = assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionZones", true);
            var flags = assembly.GetType("JueMingR.TerrariaHost.Companions.ZoneKind", true);
            object Kind(int bits) => Enum.ToObject(flags, bits);
            object Invoke(string name, params object[] args) => AccessTools.Method(zones, name).Invoke(null, args);
            object Read(string name) => AccessTools.Property(zones, name).GetValue(null);
            object Current() => Read("Current");
            object Draft() => Invoke("BeginEdit");
            int At(object map, int x, int y) => Convert.ToInt32(Call(map, "At", x, y));
            bool Paint(object target, int left, int top, int right, int bottom, int bits, bool erase = false) =>
                (bool)Call(target, "Paint", left, top, right, bottom, Kind(bits), erase);
            string root = (string)Get(host, "zoneGameDirectory");
            Require(root.StartsWith(Path.GetFullPath(Terraria.Program.SavePath) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase), "zone probe owns an isolated data root");
            void Wait() => NativeQuickItemChecks.Until(() =>
            {
                Invoke("Pump", root);
                return (bool)Read("CanEdit");
            });
            var original = Main.ActiveWorldFileData;
            var socket = Netplay.Connection.Socket;
            int mode = Main.netMode, state = Netplay.Connection.State;
            var sample = new Terraria.IO.WorldFileData(Path.Combine(root, "zone.wld"), false) { UniqueId = Guid.NewGuid() };
            try
            {
                Invoke("End");
                Main.ActiveWorldFileData = sample;
                Require(!(bool)Get(Current(), "Ready") && (bool)Call(Current(), "Has", 1, 1, Kind(4)) &&
                    Draft() == null, "missing world binding defers queries, edits and actions");
                Wait();
                object initial = Current();
                Require((bool)Get(initial, "ForbidBuild") && (int)Get(initial, "RunCount") == 0 &&
                    !(bool)Call(initial, "Intersects", 0, 0, 8400, 2400, Kind(7)), "missing document defaults and empty fast path");

                var d = Draft();
                object Map() => Get(d, "Map");
                Require(!Paint(d, 2, 2, 7, 7, 0) && Paint(d, 7, 7, 2, 2, 1) &&
                    Paint(d, 3, 3, 6, 6, 1, true) && Paint(d, 8, 8, 8, 8, 1) &&
                    (int)Call(Map(), "SizeAt", 2, 2) == 20 && (int)Call(Map(), "SizeAt", 8, 8) == 1 &&
                    At(Map(), 3, 5) == 0, "hollow ring, reverse drag and diagonal-only contact");
                Require(Paint(d, 5, 1, 5, 8, 6) && (int)Call(Map(), "SizeAt", 2, 2) == 10 &&
                    At(Map(), 5, 2) == 7 && (int)Call(Map(), "SizeAt", 5, 2) == 1 &&
                    (bool)Call(d, "Delete", 5, 2) && At(Map(), 5, 2) == 0 && At(Map(), 5, 3) == 6 &&
                    (bool)Call(d, "Undo") && !(bool)Call(d, "Undo") && At(Map(), 5, 2) == 7 &&
                    Paint(d, 5, 1, 5, 8, 6, true) && (int)Call(Map(), "SizeAt", 2, 2) == 20,
                    "mixed components, split, delete exactly one combination, single undo, merge");
                Require(Paint(d, 8, 2, 8, 2, 4) && (bool)Call(d, "Pick", 7, 2) &&
                    !(bool)Call(d, "Drop", 1, 2) && (bool)Get(d, "Holding") &&
                    Convert.ToInt32(Call(d, "PreviewAt", 8, 2, 8, 2)) == 5 && At(Map(), 8, 2) == 4 &&
                    (bool)Call(d, "Drop", 8, 2) && At(Map(), 8, 2) == 5 && At(Map(), 2, 2) == 0 &&
                    At(Map(), 7, 2) == 1 && (bool)Call(d, "Undo") && At(Map(), 8, 2) == 4 && At(Map(), 2, 2) == 1,
                    "bounds, preview, overlapping move, merge and lossless undo");
                Require(ReferenceEquals(initial, Current()) && (int)Get(Get(Draft(), "Map"), "RunCount") == 0 &&
                    (bool)Invoke("Confirm", d) && ReferenceEquals(initial, Current()) && Draft() == null,
                    "discardable session, no publication ahead of write receipt");
                Wait();
                Require(!(bool)Get(d, "Valid") && At(Current(), 2, 2) == 1 && At(Current(), 8, 2) == 4 &&
                    (bool)Call(Current(), "Intersects", 6, 1, 8, 2, Kind(4)) &&
                    !(bool)Call(Current(), "Intersects", 6, 1, 7, 2, Kind(4)), "inclusive last boundary and published receipt");
                // Old worlds may legitimately have all restrictions and only
                // movement displayed. Reading them must not rewrite that choice.
                d = Draft();
                Require(Paint(d, 20, 20, 22, 22, 7) && (bool)Invoke("Confirm", d), "publish overlap"); Wait();
                Require((bool)Invoke("SetVisible", Kind(4)), "show only movement"); Wait();
                Invoke("End"); Wait();
                int Visible() => Convert.ToInt32(Get(Current(), "Visible"));
                Require(Visible() == 4 && At(Current(), 20, 20) == 7, "existing display switches survive load");
                d = Draft();
                Require(Paint(d, 20, 20, 20, 20, 7) && Convert.ToInt32(Get(d, "VisibleOnCommit")) == 7 &&
                    (bool)Call(d, "Undo") && Convert.ToInt32(Get(d, "VisibleOnCommit")) == 4 && Visible() == 4 &&
                    Paint(d, 20, 20, 20, 20, 7) && (bool)Invoke("Confirm", d) && Visible() == 4,
                    "retrace reveals hidden layers only on receipt, and can be undone"); Wait();
                Invoke("End"); Wait();
                Require(Visible() == 7 && At(Current(), 20, 20) == 7, "all confirmed layers persist after re-entry");
                d = Draft();
                Require(Paint(d, 20, 20, 21, 21, 0, true) && Paint(d, 22, 22, 22, 22, 2, true) &&
                    (bool)Invoke("Confirm", d), "erase a saved area or a selected layer"); Wait();
                Invoke("End"); Wait();
                Require(At(Current(), 20, 20) == 0 && At(Current(), 21, 21) == 0 &&
                    At(Current(), 22, 21) == 7 && At(Current(), 22, 22) == 5 && Visible() == 7,
                    "eraser changes persist without hiding untouched layers");
                long revision = (long)Get(Current(), "Revision");
                Require((bool)Invoke("SetVisible", Kind(3)), "visibility command"); Wait();
                var custom = new Color(44, 91, 128, 61);
                Require((bool)Invoke("SetTint", Kind(4), custom), "tint command"); Wait();
                Require((long)Get(Current(), "Revision") == revision && (bool)Call(Current(), "Has", 8, 2, Kind(4)),
                    "hidden zone remains effective without route revision churn");
                Require((bool)Invoke("SetForbidBuild", false), "single-player permission"); Wait();

                Main.netMode = 1; Netplay.Connection.Socket = new CombatSocket(); Netplay.Connection.State = 10;
                Wait();
                Require((bool)Get(Current(), "ForbidBuild") && At(Current(), 8, 2) == 4 &&
                    (Color)Call(Current(), "Tint", Kind(4)) == custom && Convert.ToInt32(Get(Current(), "Visible")) == 3 &&
                    (bool)Invoke("SetForbidBuild", false) && !(bool)Get(Current(), "ForbidBuild"),
                    "same UUID network session reloads geometry and resets only build permission");
                Netplay.Connection.Socket = new CombatSocket(); Wait();
                Require((bool)Get(Current(), "ForbidBuild") && (bool)Invoke("SetVisible", Kind(7)), "reconnect resets permission"); Wait();
                Main.netMode = 0; Wait();
                Require(!(bool)Get(Current(), "ForbidBuild") && Convert.ToInt32(Get(Current(), "Visible")) == 7,
                    "multiplayer visibility never overwrites single-player permission");

                // Feed the worker's two distinct failure results at its game
                // thread boundary. The actual conflict and re-open below use
                // the real lease. No fault injection touches a live world.
                var apply = AccessTools.Method(zones, "ApplyReceipt");
                var receipt = apply.GetParameters()[0].ParameterType;
                void Reject(bool ambiguous) => apply.Invoke(null, new[] {
                    Activator.CreateInstance(receipt, BindingFlags.Instance | BindingFlags.NonPublic, null,
                        new object[] { (long)Read("AcceptedCommand"), false, null, "probe", ambiguous, false, null }, null) });
                d = Draft();
                var published = Current();
                Reject(false);
                Require(ReferenceEquals(Current(), published) && (bool)Read("CanEdit") && (bool)Get(d, "Valid"),
                    "retryable precommit failure preserves the published map and draft");
                Reject(true);
                Require(!(bool)Get(Current(), "Ready") && (bool)Get(Current(), "ForbidBuild") &&
                    (bool)Call(Current(), "Has", 1, 1, Kind(2)) && (bool)Call(Current(), "Has", 1, 1, Kind(4)) &&
                    Draft() == null && !(bool)Get(d, "Valid"), "unknown commit withdraws all stale permissions");
                Invoke("End"); Wait();
                Require(!(bool)Get(Current(), "ForbidBuild") && At(Current(), 8, 2) == 4, "reopen restores verified rules");

                var empty = AccessTools.Method(initial.GetType(), "Empty").Invoke(null, new object[] { 8400, 2400 });
                var large = Activator.CreateInstance(d.GetType(), BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new[] { empty }, null);
                Require(Paint(large, 0, 0, 8399, 2399, 7) && (int)Get(Get(large, "Map"), "RunCount") == 2400 &&
                    (int)Call(Get(large, "Map"), "SizeAt", 8388, 15) == 8400 * 2400, "world-sized rectangle costs one run per row");

                // Damage a valid byte with recovery material present. No silent
                // fallback to an empty document or rewriting the damaged file.
                string file = Path.Combine(root, "JueMingRData", "companions", "zones", sample.UniqueId.ToString("N") + ".bin");
                var bytes = File.ReadAllBytes(file);
                bytes[32] ^= 1;
                File.WriteAllBytes(file, bytes);
                d = Draft(); Require(Paint(d, 1, 1, 2, 2, 7) && (bool)Invoke("Confirm", d), "conflict submission");
                NativeQuickItemChecks.Until(() => { Invoke("Pump", root); return !(bool)Read("Saving"); });
                Require(!(bool)Get(d, "Valid") && At(Get(d, "Map"), 1, 1) == 7 && !(bool)Get(Current(), "Ready") &&
                    (bool)Get(Current(), "ForbidBuild") && (bool)Call(Current(), "Has", 1, 1, Kind(4)) &&
                    Draft() == null && File.ReadAllBytes(file).SequenceEqual(bytes),
                    "external conflict preserves bytes and unpublished edits but retires the old authority");
                Invoke("End");
                NativeQuickItemChecks.Until(() => { Invoke("Pump", root); return (bool)AccessTools.Field(zones, "locked").GetValue(null); });
                Require(!(bool)Get(Current(), "Ready") && Draft() == null && File.ReadAllBytes(file).SequenceEqual(bytes),
                    "damaged file remains protected");
                Console.WriteLine("ZONE DATA PASS rows=2400 cells=20160000 isolated-lease conflict damage reconnect");
            }
            finally
            {
                Invoke("End");
                Main.netMode = mode; Netplay.Connection.Socket = socket; Netplay.Connection.State = state;
                Main.ActiveWorldFileData = original;
                Wait();
            }
        }
    }
}
