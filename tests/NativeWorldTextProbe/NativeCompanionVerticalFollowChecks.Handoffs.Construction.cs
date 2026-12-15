using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeCompanionVerticalFollowChecks
    {
        // Isolate the prediction/primary-stream race at the same post-place
        // and post-decode boundaries. Construction() separately consumes real
        // placement and item counts. Neither case uses a live network.
        private static void PendingFooting(object host, object profiles, Player human)
        {
            const int x = 62, y = 72;
            PublishZone(host, 0, 0, 0, 0, "None", false);
            using (var run = new Scenario(host, profiles, human, "step-echo", RoomX(60), 80, () => Fill(40, 90, 80, TileID.Stone)))
            {
                var actor = run.Actor;
                var state = Get(actor, "Mobility");
                var nav = Navigator(actor);
                var peer = Make(nav.GetType());
                var assembly = host.GetType().Assembly;
                var pending = NavigationType(assembly, "CompanionPendingSteps");
                var classify = NavigationType(assembly, "CompanionRouteGrid").GetMethod("Classify", ReflectionMembers);
                var loaded = NavigationType(assembly, "CompanionNativeContact").GetMethod("Loaded", ReflectionMembers);
                var target = new Vector2(RoomX(x), y * 16 + 8);
                byte[] packet = { 11, 0, MessageID.TileManipulation, 1, x, 0, y, 0, (byte)TileID.Rope, 0, 0 };
                bool Rope(object navigator) => (bool)Call(navigator, "RopeAt", x, y);
                bool Known() => (bool)loaded.Invoke(null, new object[] { x, y });
                byte Kind() => (byte)classify.Invoke(null, new object[] { x, y });
                void Status(string name) => Set(state, "Result", Enum.Parse(Get(state, "Result").GetType(), name));
                void Predict(int type)
                {
                    Main.tile[x, y].active(true);
                    Main.tile[x, y].type = (ushort)type;
                    packet[8] = (byte)type;
                    Status("Started");
                    Set(state, "ConstructionTile", type);
                    Set(state, "ConstructionSent", false);
                    Set(state, "ConstructionEcho", false);
                    host.GetType().GetMethod("ObserveStepPrediction", ReflectionMembers).Invoke(null, new[] { actor, packet });
                }
                void Echo() => Call(host, "ObserveStepEcho", packet, 2, packet.Length - 2);
                void Image(int left) => pending.GetMethod("ReconcileArea", ReflectionMembers).Invoke(null,
                    new object[] { new Rectangle(left, y, 2, 1) });
                try
                {
                    Set(state, "Started", Main.GameUpdateCount);
                    Set(state, "Action", Enum.Parse(Get(state, "Action").GetType(), "PlaceStep"));
                    Set(state, "Target", target);
                    Set(state, "Sequence", 47);
                    Set(nav, "stepSequence", 47);
                    Set(nav, "stepGoal", target);
                    Predict(TileID.Rope);
                    host.GetType().GetMethod("ObserveStepSend", ReflectionMembers).Invoke(null, new[] { actor, packet });
                    Require(!Rope(peer) && !Known(), "another navigator cannot use a pending link even before the owner moves");
                    var frame = Make(NavigationType(assembly, "CompanionMobilityFrame"));
                    Require(!(bool)Call(nav, "FollowStep", run.Body, state, target + new Vector2(48, 0), frame) &&
                        (int)Get(nav, "stepSequence") == 0 && !Rope(nav), "moving the owner retires the plan but not the shared prediction");
                    Status("Rejected");
                    packet[4]++;
                    Echo();
                    packet[4]--;
                    packet[8] = (byte)TileID.Stone;
                    Echo();
                    packet[8] = (byte)TileID.Rope;
                    Require(!Rope(nav) && !Rope(peer), "neither rejection nor an unrelated echo releases the rope");
                    Echo();
                    Require(Rope(nav) && Rope(peer) && !(bool)Get(state, "ConstructionEcho"),
                        "late authoritative placement restores the rope but cannot revive a rejected action");
                    Predict(TileID.Stone);
                    Status("Rejected");
                    Image(x + 1);
                    Require(!Known() && Kind() == 8, "even a failed transport leaves the local stone unknown to collision and route capture");
                    Main.tile[x, y].active(false);
                    Image(x - 1);
                    Require(Known() && Kind() == 1 && !(bool)Get(state, "ConstructionEcho"), "area correction restores air without accepting the action");
                    Predict(TileID.Stone);
                    Require(!Known(), "the next prediction has its own lifetime");
                }
                finally
                {
                    pending.GetMethod("End", ReflectionMembers).Invoke(null, null);
                    Status("Idle");
                }
                Require(Known() && Kind() == 2, "world retirement cannot leave stale reservations");
            }
        }
    }
}
