using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Map;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCompanionFieldSiteChecks
    {
        internal static void Run(object context, object host, Player human, Player body, Player sibling, Action step)
        {
            const int width = 300, height = 170, floor = 82;
            var actor = Call(host, "Owned", body);
            var other = Call(host, "Owned", sibling);
            var profile = (CompanionProfile)Get(actor, "Profile");
            var identity = new CompanionTaskIdentity(profile.OwnerId, profile.Id, (long)Get(host, "session"),
                (long)Get(actor, "Generation"), profile.DataEpoch);
            var tiles = Main.tile;
            var map = Main.Map;
            var world = Main.ActiveWorldFileData;
            Guid oldWorldId = world.UniqueId;
            int oldWidth = Main.maxTilesX, oldHeight = Main.maxTilesY;
            float right = Main.rightWorld, bottom = Main.bottomWorld;
            var feet = new[] { human.Bottom, body.Bottom, sibling.Bottom };
            var velocities = new[] { human.velocity, body.velocity, sibling.velocity };
            var items = body.inventory.ToArray();
            var voidItems = body.bank4.item.ToArray();
            var pylonSystem = Main.PylonSystem;
            var memory = Get(host, "SharedWorldMemory");
            uint memoryTick = 1000;

            Dictionary<string, object> Criteria(string biome, string liquid, string purpose, string relative = "here") =>
                new Dictionary<string, object> { ["biome"] = biome, ["liquid"] = liquid, ["purpose"] = purpose,
                    ["relative_to"] = relative, ["radius"] = 250 };
            object Anchor() => Call(host, "CaptureTaskSendAnchor", human);
            CompanionTaskOutcome Read(Dictionary<string, object> args)
            {
                var request = new Dictionary<string, object>(args) { ["limit"] = 8 };
                return (CompanionTaskOutcome)Call(host, "TryGetTaskObservation", identity, "query_sites", request, Anchor());
            }
            CompanionTaskSnapshot Start(string title, Dictionary<string, object> args, string finish, string site = null)
            {
                var accepted = new Dictionary<string, object>(args) { ["finish"] = finish };
                if (site != null) accepted["site"] = site;
                var operation = new CompanionTaskStep("investigate_site", accepted);
                var task = (CompanionTaskSnapshot)Call(host, "SubmitTask", identity, title, new[] { operation }, Anchor(), Guid.NewGuid());
                Require(task.State == "accepted", title + " accepted by the ordinary task owner: " + task.Detail);
                return task;
            }
            CompanionTaskSnapshot Finish(CompanionTaskSnapshot task, int frames, List<string> progress = null)
            {
                for (int frame = 0; frame < frames && task.IsActive; frame++)
                {
                    step();
                    task = (CompanionTaskSnapshot)Call(host, "GetTask", profile.OwnerId, profile.Id, task.TaskId);
                    if (progress != null && !progress.Contains(task.Detail)) progress.Add(task.Detail);
                }
                return task;
            }
            void ClearTask() => Call(host, "StopTask", profile.OwnerId, profile.Id, null);
            void PutBody(Player player, object owner, int x)
            {
                player.Bottom = new Vector2(x * 16 + 8, floor * 16);
                player.velocity = Vector2.Zero;
                if (owner != null) Call(Get(owner, "Behavior"), "PositionChanged", player);
            }
            void Fill(Rectangle area, int liquid)
            {
                for (int y = area.Top; y < area.Bottom; y++)
                    for (int x = area.Left; x < area.Right; x++)
                    {
                        var tile = new Tile { liquid = liquid >= 0 ? (byte)255 : (byte)0 };
                        if (liquid >= 0) tile.liquidType(liquid);
                        Main.tile[x, y] = tile;
                    }
            }
            void Index()
            {
                NativeQuickItemChecks.Until(() =>
                {
                    Call(memory, "Update", (ulong)++memoryTick);
                    return (bool)Get(memory, "DocumentsLoaded") &&
                        ((string)Get(memory, "SiteCoverage")).Contains(width * height + "/" + width * height);
                });
            }
            string TokenAt(CompanionTaskOutcome outcome, int minX, int maxX)
            {
                foreach (string row in outcome.Detail.Split('\n'))
                {
                    int open = row.IndexOf('('), split = row.IndexOf(',', open + 1), id = row.IndexOf("site:", StringComparison.Ordinal);
                    if (open >= 0 && split > open && id >= 0 && Int32.TryParse(row.Substring(open + 1, split - open - 1), out int x) &&
                        x >= minX && x <= maxX) return row.Substring(id, 37);
                }
                return null;
            }
            try
            {
                ClearTask();
                // The field specimen has its own dimensions, tiles and durable
                // observations. Reusing an earlier world ID would load an
                // unrelated terrain document into this new geometry.
                world.UniqueId = Guid.NewGuid();
                Main.maxTilesX = width; Main.maxTilesY = height;
                Main.rightWorld = width * 16; Main.bottomWorld = height * 16;
                Main.tile = new Tile[width, height];
                Main.Map = new WorldMap(width, height);
                for (int x = 0; x < width; x++)
                    for (int y = 0; y < height; y++)
                    {
                        var tile = new Tile();
                        if (y == floor || x >= 174 && x <= 270 && y > floor && y < 121)
                        { tile.active(true); tile.type = (ushort)(x >= 174 ? TileID.Sand : TileID.Stone); }
                        Main.tile[x, y] = tile;
                    }
                PutBody(human, null, 69); PutBody(body, actor, 72); PutBody(sibling, other, 50);
                Main.PylonSystem = new TeleportPylonsSystem();
                Main.PylonSystem.Pylons.Add(new TeleportPylonInfo { PositionInTiles = new Point16(171, floor - 1), TypeOfPylon = TeleportPylonType.Desert });
                Main.PylonSystem.Pylons.Add(new TeleportPylonInfo { PositionInTiles = new Point16(158, floor - 1), TypeOfPylon = TeleportPylonType.Shimmer });
                for (int i = 0; i < body.inventory.Length; i++) body.inventory[i] = new Item();
                for (int i = 0; i < body.bank4.item.Length; i++) body.bank4.item[i] = new Item();
                body.inventory[0] = new Item(ItemID.WoodFishingPole);
                Index();

                var desert = Criteria("沙漠", "水", "fish");
                var clue = Read(desert);
                Require(clue.Detail.Contains("晶塔只能提示调查区域") && !clue.Detail.Contains("实际有液体"),
                    "a live Desert Pylon only offers an area clue without any water: " + clue.Detail);
                var shimmerGoal = Criteria(null, "微光", "stand", "companion");
                shimmerGoal.Remove("biome");
                Require(Read(shimmerGoal).Detail.Contains("微光晶塔只能提示调查区域"),
                    "a liquid-only Shimmer query can use an original pylon as a clue while the surrounding area is dry");
                var noBait = Finish(Start("往沙漠池边试钓", desert, "fish"), 6);
                Require(noBait.State == "failed" && noBait.Detail.Contains("鱼饵") &&
                    Vector2.DistanceSquared(body.Bottom, new Vector2(72 * 16 + 8, floor * 16)) < 16 * 16,
                    "native gear precondition preserves position and does not claim fishing");
                ClearTask();
                NativeCompanionFieldChatChecks.CheckMissingBait(host, body, step);

                PutBody(body, actor, 72);
                NativeCompanionContinuityChecks.Material(context, host, human, body, step);

                var shimmer = new Rectangle(82, 79, 5, 3);
                Fill(shimmer, 3);
                PutBody(body, actor, 75);
                // A small raw liquid witness is usable even before its
                // newly made pool has appeared in the world memory catalog.
                var light = Read(shimmerGoal);
                Require(light.Value != null && light.Detail.Contains("微光液体") && light.Detail.Contains("池界和落脚待核实"),
                    "fresh unregistered Shimmer liquid is reported separately from a durable pond: " + light.Detail);
                var arrival = Finish(Start("找那片亮水，过去原地等", shimmerGoal, "stay", light.Value), 420);
                var movement = GetOptional(actor, "TaskTravel");
                var navigator = Get(Get(actor, "Behavior"), "Navigator");
                Require(arrival.State == "succeeded" && arrival.Attempts.Last().Detail.Contains("留在这里等候") &&
                    movement != null && (bool)Get(movement, "Arrived") &&
                    Math.Abs(body.Center.X / 16f - 82) < 11,
                    "the native stand goal actually reaches an original nearby footing: " + arrival.State + "/" + arrival.Detail +
                    " body=" + body.Bottom + " velocity=" + body.velocity + " target=" +
                    (movement == null ? "(none)" : Convert.ToString(Get(movement, "Feet"))) + " route=" + Get(navigator, "QueryStatus") +
                    " supported=" + Get(navigator, "Supported") + " controls=" + body.controlLeft + "/" + body.controlRight);
                Vector2 settled = body.Bottom;
                for (int i = 0; i < 16; i++) step();
                Require(!body.wet && Vector2.DistanceSquared(settled, body.Bottom) < 16 * 16,
                    "the original body remains on the dry bank after completing the stand action");
                Console.WriteLine("PASS field site Shimmer liquid: current unregistered witness to actual persistent dry bank standby at " + body.Bottom);
                ClearTask();
                PutBody(body, actor, 75);
                NativeCompanionContinuityChecks.Shimmer(context, host, human, body, sibling, step, shimmer);
                PutBody(body, actor, 75);
                NativeCompanionFieldChatChecks.CheckShimmer(host, body, step, shimmer);

                Fill(shimmer, -1);
                var wrong = new Rectangle(84, 80, 14, 8);
                var dry = new Rectangle(127, 80, 15, 8);
                var real = new Rectangle(241, 80, 9, 10);
                Fill(wrong, 0); Fill(dry, 0); Fill(real, 0);
                for (int x = 84; x < 99; x++) Main.tile[x, 88] = Solid(TileID.Stone);
                for (int x = 127; x < 142; x++) Main.tile[x, 88] = Solid(TileID.Stone);
                var dirty = new Rectangle(79, 74, 176, 19);
                Call(memory, "Mark", dirty, true);
                PutBody(body, actor, 77);
                Index();
                var observed = Read(desert);
                var wrongRef = TokenAt(observed, 84, 98);
                var dryRef = TokenAt(observed, 127, 142);
                Require(wrongRef != null && dryRef != null && TokenAt(observed, 241, 249) != null,
                    "real raw local and indexed water are available without pretending candidate points are archive entries: " + observed.Detail);

                var move = new CompanionTaskStep("move_to", new Dictionary<string, object> { ["destination"] = "site", ["reference"] = wrongRef });
                var wrongTask = (CompanionTaskSnapshot)Call(host, "SubmitTask", identity, "核实沙漠池", new[] { move }, Anchor(), Guid.NewGuid());
                var badBiome = Finish(wrongTask, 550);
                Require(badBiome.State == "failed" && badBiome.Detail.Contains("原版没有判定为沙漠"),
                    "actual water in the wrong original biome cannot be used as the goal: " + badBiome.Detail);

                Fill(wrong, -1);
                Fill(dry, -1);
                for (int x = wrong.Left; x < wrong.Right; x++) Main.tile[x, floor] = Solid(TileID.Stone);
                for (int x = dry.Left; x < dry.Right; x++) Main.tile[x, floor] = Solid(TileID.Stone);
                Call(memory, "Mark", Rectangle.Union(wrong, dry), true);
                Index();
                // Leave the old site handle intact, as if the pool drained
                // between the model's result and task admission.
                var pages = (IDictionary)Get(Get(memory, "live"), "Pages");
                int pageId = 80 / 50 * ((width + 49) / 50) + 241 / 50;
                var oldStyleSamples = (IDictionary)Get(pages[pageId], "Samples");
                Require(oldStyleSamples.Contains(0x20000), "current world scan has a new surface sample for water");
                oldStyleSamples.Remove(0x20000); // real page in the older 74eaf7ef shape retains its verified amount
                Require(Read(desert).Detail.Contains("当前区域索引线索"), "existing index without a water sample still offers an actual area to investigate");
                body.inventory[5] = new Item(ItemID.Worm) { stack = 20 };
                PutBody(body, actor, 151);
                var activity = new List<string>();
                var fish = Finish(Start("挑离我近的合格沙地池，到后一直钓", desert, "fish", dryRef), 2800, activity);
                var actualFishing = GetOptional(actor, "Fishing");
                Require(fish.State == "succeeded" && actualFishing != null && (bool)Get(actualFishing, "CastConfirmed") &&
                    body.ZoneDesert && body.Center.X / 16f > 227 &&
                    Main.projectile.Any(p => p.active && p.bobber && p.owner == body.whoAmI && p.wet) &&
                    activity.Any(line => line.Contains("液体已变化")),
                    "a drained nearer candidate is rechecked, and the different unmarked pool yields the actor's real ongoing wet float: " +
                    fish.State + "/" + fish.Detail + " position=" + body.Center + " biome=" + body.ZoneDesert + " progress=" + String.Join(" | ", activity.Take(20)));
                for (int i = 0; i < 16; i++) step();
                Require(ReferenceEquals(actualFishing, GetOptional(actor, "Fishing")), "finishing the finite receipt keeps the actual persistent fishing activity");
                Console.WriteLine("PASS field sites: live pylon clue only, referred shallow Shimmer and actual standby, no bait, wrong biome, dry nearer site, and a real persistent wet cast at the separate unmarked desert pool.");
                Fill(real, 2);
                bool HasWetLine() => Main.projectile.Any(p => p.active && p.bobber && p.owner == body.whoAmI && p.wet);
                for (int i = 0; i < 160 && ((bool)Get(actualFishing, "CastConfirmed") || HasWetLine()); i++) step();
                Require(ReferenceEquals(actualFishing, GetOptional(actor, "Fishing")) && !(bool)Get(actualFishing, "CastConfirmed") &&
                    !HasWetLine(),
                    "a genuine liquid-type change invalidates the persistent water-cast without completing a different fishing goal");
                Console.WriteLine("PASS field sites: converting the established water pool to honey retires its native wet line.");
                Fill(real, 0);
                Call(memory, "Mark", real, true);
                Index();
                ClearTask();
                PutBody(body, actor, 232);
                NativeCompanionFieldChatChecks.CheckDesert(host, body, step);

                ClearTask();
                // This column is just outside the former centre +/-24
                // lookup. Use only its page witness, with no fallback to a
                // different clue, so reaching it proves the legacy path.
                Fill(new Rectangle(100, 79, 1, 3), 0);
                for (int x = 102; x <= 147; x++)
                    for (int y = 89; y <= 133; y++) Main.tile[x, y] = Solid(TileID.SnowBlock);
                Call(memory, "Mark", new Rectangle(100, 77, 48, 57), true);
                PutBody(body, actor, 118);
                Index();
                int edgePageId = 79 / 50 * ((width + 49) / 50) + 100 / 50;
                var edgeSamples = (IDictionary)Get(pages[edgePageId], "Samples");
                Require(edgeSamples.Contains(0x20000), "a current native scan witnessed the page-edge liquid");
                edgeSamples.Remove(0x20000);
                var snow = Criteria("雪原", "水", "stand", "companion");
                snow["radius"] = 19;
                var edge = Read(snow);
                var edgeRef = TokenAt(edge, 125, 125);
                Require(edgeRef != null && edge.Detail.Contains("当前区域索引线索") && TokenAt(edge, 100, 100) == null,
                    "old snow page offers a verified count clue without claiming the actual edge coordinate: " + edge.Detail);
                var edgeMove = new CompanionTaskStep("move_to", new Dictionary<string, object> { ["destination"] = "site", ["reference"] = edgeRef });
                var edgeResult = Finish((CompanionTaskSnapshot)Call(host, "SubmitTask", identity, "去雪原水边", new[] { edgeMove },
                    Anchor(), Guid.NewGuid()), 900);
                Require(edgeResult.State == "succeeded" && body.ZoneSnow && !body.wet && Math.Abs(body.Center.X / 16f - 100) < 8,
                    "a separately verified original snow biome route reaches the wet edge through the exact old page: " +
                    edgeResult.State + "/" + edgeResult.Detail + " position=" + body.Center + " snow=" + body.ZoneSnow);
                Console.WriteLine("PASS field sites: old unsampled page at (125,75) refines to real Snow water on first column x100 and original dry arrival.");

                ClearTask();
                // Both shores meet the original desert count from the
                // broader scene. Only the far pool's own page has the
                // coarse hint, and the companion starts nearer that pool.
                for (int x = 150; x < 200; x++)
                    for (int y = floor; y < 100; y++)
                        if (Main.tile[x, y].nactive() && Main.tile[x, y].type == TileID.Sand)
                            Main.tile[x, y] = Solid(TileID.Stone);
                for (int x = 138; x < 286; x++)
                    for (int y = 100; y < 137; y++) Main.tile[x, y] = Solid(TileID.Sand);
                var nearPool = new Rectangle(192, 80, 8, 10);
                Fill(nearPool, 0);
                Call(memory, "Mark", new Rectangle(138, 77, 148, 61), true);
                PutBody(human, null, 207);
                PutBody(body, actor, 232);
                Index();
                var nearPage = (IDictionary)Get(pages[pageId - 1], "Counts");
                var farPage = (IDictionary)Get(pages[pageId], "Counts");
                Require(!nearPage.Contains((int)TileID.Sand) && (int)farPage[(int)TileID.Sand] >= 28,
                    "native material pages provide deliberately opposite coarse biome evidence");
                var two = Read(desert);
                var nearRef = TokenAt(two, nearPool.Left, nearPool.Right - 1);
                var farRef = TokenAt(two, real.Left, real.Right - 1);
                Require(nearRef != null && farRef != null && two.Value == nearRef,
                    "current pool witnesses rank by distance from the player despite the farther sandier page: " + two.Detail);
                bool WetAt(Rectangle pool) => Main.projectile.Any(p => p.active && p.bobber && p.wet &&
                    p.owner == body.whoAmI && pool.Contains(p.Center.ToTileCoordinates()));
                var farCast = new CompanionTaskStep("fish_at", new Dictionary<string, object> { ["destination"] = "site", ["reference"] = farRef });
                var farResult = Finish((CompanionTaskSnapshot)Call(host, "SubmitTask", identity, "核实远水池", new[] { farCast },
                    Anchor(), Guid.NewGuid()), 1400);
                Require(farResult.State == "succeeded" && body.ZoneDesert && WetAt(real),
                    "the competing farther pool is itself verified by original desert and owned wet bobber: " + farResult.Detail);
                ClearTask();
                PutBody(body, actor, 232);
                var nearest = Start("去离我近的实际沙漠水池钓鱼", desert, "fish", farRef);
                PutBody(human, null, 236); // The submitted role reference is frozen at x207.
                var nearestResult = Finish(nearest, 2400);
                Require(nearestResult.State == "succeeded" && body.ZoneDesert && WetAt(nearPool) && !WetAt(real),
                    "the measured commission casts in the nearer originally qualified pool rather than the supplied far hint: " +
                    nearestResult.Detail + " body=" + body.Center);
                Console.WriteLine("PASS field sites: two original desert wet casts, nearest from the player's frozen x207 despite the farther sandier page and supplied far hint.");
            }
            finally
            {
                ClearTask();
                world.UniqueId = oldWorldId;
                Main.tile = tiles; Main.Map = map;
                Main.maxTilesX = oldWidth; Main.maxTilesY = oldHeight; Main.rightWorld = right; Main.bottomWorld = bottom;
                Main.PylonSystem = pylonSystem;
                Array.Copy(items, body.inventory, items.Length);
                Array.Copy(voidItems, body.bank4.item, voidItems.Length);
                human.Bottom = feet[0]; body.Bottom = feet[1]; sibling.Bottom = feet[2];
                human.velocity = velocities[0]; body.velocity = velocities[1]; sibling.velocity = velocities[2];
                Call(Get(actor, "Behavior"), "PositionChanged", body); Call(Get(other, "Behavior"), "PositionChanged", sibling);
            }
        }

        private static Tile Solid(int type)
        { var tile = new Tile { type = (ushort)type }; tile.active(true); return tile; }
    }
}
