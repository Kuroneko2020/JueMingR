using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    // 第一步本能层的跟随断言：能走就走、遇坎试跳、卡住会退避、主人起跳不跟跳，
    // 以及每帧原版预测次数的工作量上界。旧路线与走廊的检查随实现删除，不在本文件。
    internal static class NativeCompanionInstinctChecks
    {
        private const int Width = 160;
        private const int Height = 160;
        private const int Floor = 60;

        internal static void Run(object context)
        {
            new Harmony("JueMingR.Tests.QuickItemOutlets").Unpatch(AccessTools.Method(typeof(Player), "Spawn"),
                HarmonyPatchType.Prefix, "JueMingR.Tests.QuickItemOutlets");
            Main.spawnTileX = 60; Main.spawnTileY = 58;
            Main.leftWorld = Main.topWorld = 0; Main.rightWorld = Main.maxTilesX * 16; Main.bottomWorld = Main.maxTilesY * 16;
            Fill(2, 118, Floor, TileID.Stone);
            NativeCompanionCoreLifecycleChecks.PrepareHuman();
            var host = Get(context, "Companions");
            var profiles = Get(host, "profiles");
            NativeQuickItemChecks.Until(() => { Call(context, "UpdateRuntime"); Call(host, "Update", 0UL); return (bool)Get(profiles, "Ready"); });
            var originalTiles = Main.tile;
            int oldWidth = Main.maxTilesX, oldHeight = Main.maxTilesY;
            float oldRight = Main.rightWorld, oldBottom = Main.bottomWorld;
            var human = Main.LocalPlayer;
            var ownerStart = human.position;
            var ownerSpeed = human.velocity;
            try
            {
                Main.maxTilesX = Width; Main.maxTilesY = Height;
                Main.rightWorld = Width * 16; Main.bottomWorld = Height * 16;
                Terraria.Initializers.WingStatsInitializer.Load();
                FlatWalk(host, profiles, human);
                StepJump(host, profiles, human);
                OwnerHopNoMimic(host, profiles, human);
                StuckRetreat(host, profiles, human);
                DetourDrop(host, profiles, human);
                StairClimb(host, profiles, human);
                PlatformToGround(host, profiles, human);
                JumpOutPit(host, profiles, human);
                BlockStairs(host, profiles, human);
                WorkloadBound(host, profiles, human);
                RoofDropBesideLedge(host, profiles, human);
                ClimbPlatformLadder(host, profiles, human);
                ClimbPlatformLadderMovingOwner(host, profiles, human);
                ThreatDodgeJumpsFully(host, profiles, human);
                PathLineTrail(host, profiles, human);
            }
            finally
            {
                Main.tile = originalTiles;
                Main.maxTilesX = oldWidth; Main.maxTilesY = oldHeight;
                Main.rightWorld = oldRight; Main.bottomWorld = oldBottom;
                human.position = ownerStart; human.velocity = ownerSpeed;
            }
        }

        // 能走就走：平地上跟随主人，全程不按跳。
        private static void FlatWalk(object host, object profiles, Player human)
        {
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-flat", x, Floor, () => Fill(2, 118, Floor, TileID.Stone)))
            {
                float startX = run.Body.Center.X;
                bool jumped = false;
                for (int tick = 0; tick < 140; tick++)
                {
                    run.StepToward(new Vector2(x + 240, Floor * 16), new Vector2(3.2f, 0));
                    if (run.Body.controlJump) jumped = true;
                }
                Console.WriteLine(FormattableString.Invariant($"INSTINCT flat startX={startX:F1} endX={run.Body.Center.X:F1} jumped={jumped} bottom={run.Body.Bottom.Y:F1}"));
                Require(run.Body.Center.X > startX + 60f, "flat: the companion advances toward a moving owner on the same floor");
                Require(!jumped, "flat: walking toward a same-floor owner never presses jump");
                Require(Math.Abs(run.Body.Bottom.Y - Floor * 16) < 4f, "flat: the companion stays on the floor");
            }
        }

        // 遇坎试跳：前方两格高的台阶，主人站在台阶上，队友必须起跳。
        private static void StepJump(object host, object profiles, Player human)
        {
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-step", x, Floor, () =>
            {
                Fill(2, 118, Floor, TileID.Stone);
                Fill(70, 83, Floor - 1, TileID.Stone);
                Fill(70, 83, Floor - 2, TileID.Stone);
            }))
            {
                human.Bottom = new Vector2(76 * 16 + 8, (Floor - 2) * 16);
                bool jumped = false;
                float highest = float.MaxValue;
                for (int tick = 0; tick < 240; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    if (run.Body.controlJump) jumped = true;
                    if (run.Body.Bottom.Y < highest) highest = run.Body.Bottom.Y;
                }
                Console.WriteLine(FormattableString.Invariant($"INSTINCT step jumped={jumped} highest={highest:F1} bottom={run.Body.Bottom.Y:F1} owner={human.Bottom.Y:F1}"));
                Require(jumped, "step: a two-tile step between the companion and its owner produces a jump");
                Require(highest < Floor * 16 - 24f, "step: the companion actually rises above the lower floor");
            }
        }

        // 主人随意起跳不跟跳：主人离地期间队友不按跳。
        private static void OwnerHopNoMimic(object host, object profiles, Player human)
        {
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-hop", x, Floor, () => Fill(2, 118, Floor, TileID.Stone)))
            {
                bool jumped = false;
                for (int tick = 0; tick < 60; tick++)
                {
                    float rise = tick < 14 ? -4f : tick < 28 ? 0f : 4f;
                    run.StepOwner(new Vector2(0f, tick < 28 ? rise : Math.Min(rise, 0f)));
                    if (run.Body.controlJump) jumped = true;
                }
                // 主人回到地面再收尾，否则回收队友时容易超时。
                human.Bottom = new Vector2(x, Floor * 16);
                human.velocity = Vector2.Zero;
                for (int tick = 0; tick < 4; tick++) run.StepOwner(Vector2.Zero);
                Console.WriteLine(FormattableString.Invariant($"INSTINCT hop jumped={jumped} ownerBottom={human.Bottom.Y:F1} body={run.Body.Bottom.Y:F1}"));
                Require(!jumped, "hop: an owner's casual hop on the same floor does not make the companion jump");
                Require(Math.Abs(run.Body.Bottom.Y - Floor * 16) < 4f, "hop: the companion stays on the floor during the owner's hop");
            }
        }

        // 卡住会退避换向：被高墙挡住时不永久站着，会离开原位。
        private static void StuckRetreat(object host, object profiles, Player human)
        {
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-wall", x, Floor, () =>
            {
                Fill(2, 118, Floor, TileID.Stone);
                for (int row = Floor - 20; row < Floor; row++) Fill(70, 70, row, TileID.Stone);
            }))
            {
                human.Bottom = new Vector2(80 * 16 + 8, Floor * 16);
                float startX = run.Body.Center.X, furthest = startX, retreated = float.MaxValue;
                for (int tick = 0; tick < 300; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    if (run.Body.Center.X > furthest) furthest = run.Body.Center.X;
                    if (tick > 60 && run.Body.Center.X < retreated) retreated = run.Body.Center.X;
                }
                Console.WriteLine(FormattableString.Invariant($"INSTINCT wall startX={startX:F1} furthest={furthest:F1} retreated={retreated:F1}"));
                Require(furthest > startX + 16f, "wall: the companion first approaches the obstacle");
                Require(retreated < furthest - 16f, "wall: a blocked companion backs away instead of standing forever");
            }
        }

        // 必须绕路：上层被墙堵死，只能退到平台边缘跳下去，再从下层绕到主人身边。
        private static void DetourDrop(object host, object profiles, Player human)
        {
            const int upper = 60, lower = 70;
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-detour", x, upper, () =>
            {
                Fill(45, 69, upper, TileID.Stone);
                Fill(30, 95, lower, TileID.Stone);
                for (int row = upper - 20; row < upper; row++) Fill(70, 70, row, TileID.Stone);
            }))
            {
                human.Bottom = new Vector2(82 * 16 + 8, lower * 16);
                var predictions = PredictionsProperty(host);
                int worst = 0;
                bool reached = false;
                for (int tick = 0; tick < 900 && !reached; tick++)
                {
                    int before = ReadPredictions(predictions);
                    run.StepOwner(Vector2.Zero);
                    SettleRoutes(host);
                    int after = ReadPredictions(predictions);
                    if (before >= 0 && after >= 0 && after - before > worst) worst = after - before;
                    reached = Math.Abs(run.Body.Bottom.Y - lower * 16) < 4f &&
                        Math.Abs(run.Body.Center.X - human.Center.X) <= 48f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT detour reached={reached} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom} worstPredictionsPerTick={worst}"));
                Require(reached, "detour: a blocked upper level is left by dropping to the lower floor and walking around");
                Require(run.Body.active && !run.Body.dead, "detour: the companion survives the drop");
                if (predictions != null) Require(worst <= 600, "detour: a route search tick stays within the bounded prediction budget");
            }
        }

        // 斜向楼梯：从地面一路走上右侧的斜坡楼梯，到主人身边。
        private static void StairClimb(object host, object profiles, Player human)
        {
            const int floor = 70, first = 60, steps = 10;
            const float x = 50 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-stairs", x, floor, () =>
            {
                Fill(30, 110, floor, TileID.Stone);
                for (int i = 0; i < steps; i++)
                {
                    int column = first + i, row = floor - 1 - i;
                    for (int fill = row + 1; fill < floor; fill++) Fill(column, column, fill, TileID.Stone);
                    Tile tile = Main.tile[column, row];
                    tile.active(true); tile.type = TileID.Stone;
                    tile.slope(2);
                }
            }))
            {
                human.Bottom = new Vector2((first + steps) * 16 + 8, (floor - steps) * 16);
                bool reached = false;
                for (int tick = 0; tick < 600 && !reached; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    reached = Math.Abs(run.Body.Center.X - human.Center.X) <= 48f &&
                        Math.Abs(run.Body.Bottom.Y - human.Bottom.Y) <= 24f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT stairs reached={reached} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom}"));
                Require(reached, "stairs: the companion walks up a diagonal staircase to its owner");
            }
        }

        // 基地平台到地面：队友在高处平台上，主人在下方远处地面。
        private static void PlatformToGround(object host, object profiles, Player human)
        {
            const int floor = 70, platform = 62;
            const float x = 50 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-plat", x, platform, () =>
            {
                Fill(30, 110, floor, TileID.Stone);
                Fill(44, 56, platform, TileID.Platforms);
            }))
            {
                human.Bottom = new Vector2(78 * 16 + 8, floor * 16);
                bool reached = false;
                for (int tick = 0; tick < 600 && !reached; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    reached = Math.Abs(run.Body.Bottom.Y - floor * 16) < 4f &&
                        Math.Abs(run.Body.Center.X - human.Center.X) <= 48f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT platformGround reached={reached} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom}"));
                Require(reached, "platformGround: the companion leaves a high platform and reaches an owner on the ground below");
            }
        }

        // 能跳出来的坑：从里面跳得回外面，所以允许进去，并且应该走到主人身边。
        private static void JumpOutPit(object host, object profiles, Player human)
        {
            const int upper = 68, pit = 71;
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-jumppit", x, upper, () =>
            {
                Fill(30, 69, upper, TileID.Stone);
                Fill(74, 110, upper, TileID.Stone);
                Fill(70, 72, pit, TileID.Stone);
                for (int row = upper - 6; row < pit; row++) Fill(73, 73, row, TileID.Stone);
            }))
            {
                human.Bottom = new Vector2(71 * 16 + 8, pit * 16);
                bool reached = false;
                for (int tick = 0; tick < 500 && !reached; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    reached = Math.Abs(run.Body.Bottom.Y - pit * 16) < 4f &&
                        Math.Abs(run.Body.Center.X - human.Center.X) <= 48f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT jumpPit reached={reached} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom}"));
                Require(reached, "jumpPit: a pit it can jump out of is entered and the owner inside is reached");
            }
        }

        // 整块台阶楼梯：每格高一格的整块砖，不是斜坡砖。
        private static void BlockStairs(object host, object profiles, Player human)
        {
            const int ground = 70, steps = 15, first = 60;
            const float x = 55 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-blockstairs", x, ground, () =>
            {
                Fill(30, 120, ground, TileID.Stone);
                for (int i = 0; i < steps; i++)
                {
                    int column = first + i;
                    for (int row = ground - 1 - i; row < ground; row++) Fill(column, column, row, TileID.Stone);
                }
            }))
            {
                human.Bottom = new Vector2((first + steps) * 16 + 8, (ground - steps) * 16);
                bool reached = false;
                for (int tick = 0; tick < 700 && !reached; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    reached = Math.Abs(run.Body.Center.X - human.Center.X) <= 48f &&
                        Math.Abs(run.Body.Bottom.Y - human.Bottom.Y) <= 24f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT blockStairs reached={reached} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom}"));
                Require(reached, "blockStairs: the companion climbs a staircase of full blocks to its owner");
            }
        }

        // 基地式多层：主人在右上方墙后，只能穿平台下到地面，再从右侧一层层跳上去。
        // 路线里的穿平台下落若在空着的时候朝主人漂移，身体会落在右边的实心台上穿不下去，
        // 整条路线被丢弃后重搜，于是它在屋顶与中间层之间来回徘徊，永远到不了主人身边。
        private static void RoofDropBesideLedge(object host, object profiles, Player human)
        {
            const int roof = 50, middle = 56, floor = 62;
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-roofdrop", x, roof, () =>
            {
                Fill(30, 110, floor, TileID.Stone);
                Fill(45, 62, roof, TileID.Platforms);
                Fill(45, 58, middle, TileID.Platforms);
                Fill(59, 62, middle, TileID.Stone);
                for (int row = roof - 20; row <= middle + 2; row++) Fill(63, 63, row, TileID.Stone);
                Fill(66, 92, floor - 3, TileID.Platforms);
                Fill(70, 92, floor - 6, TileID.Platforms);
                Fill(74, 92, floor - 9, TileID.Platforms);
            }))
            {
                human.Bottom = new Vector2(80 * 16 + 8, (floor - 9) * 16);
                bool reached = false, leftRoof = false, returnedToRoof = false;
                int tick = 0;
                int requestsBefore = PlannerValue(host, "Requests");
                var trace = new System.Text.StringBuilder();
                for (; tick < 900 && !reached; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    SettleRoutes(host);
                    if (run.Body.Bottom.Y > roof * 16 + 32f) leftRoof = true;
                    // 回到屋顶 = 真的站上去了（下落后速度被原版清零）。
                    // 只看"高度差不多、速度很小"会把起跳最高点正好路过屋顶高度算进去——测试世界只有 160 行，
                    // 60 行以上是低重力区，从地面满跳的最高点就在屋顶高度附近。
                    else if (leftRoof && Math.Abs(run.Body.Bottom.Y - roof * 16) < 2f && Math.Abs(run.Body.velocity.Y) < .0001f)
                        returnedToRoof = true;
                    if (tick % 30 == 0) trace.Append(FormattableString.Invariant($"[{tick}:{run.Body.Center.X:F0},{run.Body.Bottom.Y:F0}]"));
                    reached = Math.Abs(run.Body.Center.X - human.Center.X) <= 48f &&
                        Math.Abs(run.Body.Bottom.Y - human.Bottom.Y) <= 24f;
                }
                int requests = PlannerValue(host, "Requests") - requestsBefore;
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT roofDrop reached={reached} tick={tick} returnedToRoof={returnedToRoof} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom} routeRequests={requests} worstCells={PlannerValue(host, "WorstCells")}"));
                Console.WriteLine("INSTINCT roofDrop trace " + trace);
                Require(reached, "roofDrop: the companion drops through the platform stack and reaches an owner behind the wall");
                Require(!returnedToRoof, "roofDrop: once below the roof the companion never climbs back onto it");
                // 这个场景必须真的用到长期路线层：现选层自己走不通，只能靠路线给方向。
                Require(requests >= 1, "roofDrop: the long-range route layer is consulted when the short-range layer cannot progress");
                // 重算次数有上限（单次任务 100 次）；这条远路不应该靠反复重搜走出来。
                Require(requests <= 100, "roofDrop: recomputes stay within the per-task limit of 100");
            }
        }

        // 工作量：每帧的原版预测次数有上界；现选层的逐帧预演步数也有上界。
        private static void WorkloadBound(object host, object profiles, Player human)
        {
            const float x = 60 * 16 + 8;
            var predictions = PredictionsProperty(host);
            var selector = host.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionStepSelector");
            var worstSteps = selector?.GetProperty("WorstStepsPerTick", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            var resetSteps = selector?.GetMethod("ResetWorst", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            resetSteps?.Invoke(null, null);
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-workload", x, Floor, () => Fill(2, 118, Floor, TileID.Stone)))
            {
                int worst = 0;
                for (int tick = 0; tick < 140; tick++)
                {
                    int before = ReadPredictions(predictions);
                    run.StepToward(new Vector2(x + 240, Floor * 16), new Vector2(3.2f, 0));
                    int after = ReadPredictions(predictions);
                    if (before >= 0 && after >= 0 && after - before > worst) worst = after - before;
                }
                int forecast = worstSteps == null ? -1 : (int)worstSteps.GetValue(null);
                Console.WriteLine(FormattableString.Invariant($"INSTINCT workload worstPredictionsPerTick={worst} available={predictions != null} worstForecastStepsPerTick={forecast}"));
                if (predictions == null)
                {
                    Console.WriteLine("INSTINCT workload: prediction counter unavailable in this configuration; bound not asserted");
                }
                else
                {
                    Require(worst <= 64, "workload: one follow tick stays within the bounded native prediction budget");
                }
                // 现选层每帧最多把"候选数 × 窗口帧数"推演完：候选按规则枚举——走 2 条（左、右）、
                // 跳 6 条（左/右/原地 × 满跳/短跳）、先停稳再原地跳 1 条、穿平台 1 条，共 10 条；
                // 窗口按身体重力与起跳速度算、上限 120 帧，所以结构上界是 1200。这个断言证明它不会随时间无界增长。
                Require(forecast >= 0 && forecast <= 1200, "workload: one follow tick stays within the bounded forecast budget");
                // 长期路线层每次重算在主线程抄的地形有界：区域上限 96 格宽 × 64 格高。
                int cells = PlannerValue(host, "WorstCells");
                Console.WriteLine(FormattableString.Invariant($"INSTINCT workload worstRouteCellsPerRequest={cells}"));
                if (cells >= 0) Require(cells <= 96 * 64, "workload: one route request captures at most the bounded 96x64 region");
            }
        }

        // 路径线第一版的数据：队友在走时能取到"接下来这一小段"的轨迹，并且这段轨迹是朝主人去的。
        // 画出来的线本身要靠实机看；这里只证明画线要用的数据确实存在、方向正确、不会越界。
        private static void PathLineTrail(object host, object profiles, Player human)
        {
            const float x = 60 * 16 + 8;
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var assembly = host.GetType().Assembly;
            var navigatorProperty = assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionBehaviorHost")?.GetProperty("Navigator", Any);
            var copy = navigatorProperty?.PropertyType.GetMethod("CopyPredictedTrail", Any);
            var behaviorField = assembly.GetType("JueMingR.TerrariaHost.Companions.HostCompanions+Actor")?.GetField("Behavior", Any);
            Require(copy != null && behaviorField != null, "pathLine: the navigator exposes its current short predicted trail");
            // 默认开启：配置页的开关默认打开。
            Require(new CompanionBehavior().PathLineEnabled &&
                new CompanionBehavior().SettingValue(CompanionSetting.PathLine) == 1, "pathLine: the switch defaults to on");
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-pathline", x, Floor, () => Fill(2, 118, Floor, TileID.Stone)))
            {
                var navigator = navigatorProperty.GetValue(behaviorField.GetValue(run.Actor));
                var trail = new Vector2[160];
                var half = new Vector2(run.Body.width * .5f, run.Body.height * .5f);
                int framesWithTrail = 0, framesTowardOwner = 0, worst = 0;
                for (int tick = 0; tick < 140; tick++)
                {
                    run.StepToward(new Vector2(x + 240, Floor * 16), new Vector2(3.2f, 0));
                    int count = (int)copy.Invoke(navigator, new object[] { trail });
                    if (count <= 0) continue;
                    framesWithTrail++;
                    if (count > worst) worst = count;
                    // 轨迹存的是身体左上角；换算成身体中心再和主人比，线的末端不能比身体离主人更远。
                    Vector2 end = trail[count - 1] + half;
                    if (Math.Abs(end.X - human.Center.X) <= Math.Abs(run.Body.Center.X - human.Center.X) + .5f) framesTowardOwner++;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT pathLine framesWithTrail={framesWithTrail} towardOwner={framesTowardOwner} worstPoints={worst}"));
                Require(framesWithTrail > 0, "pathLine: a moving companion exposes the short predicted trail");
                Require(framesTowardOwner == framesWithTrail, "pathLine: the exposed trail leads toward the owner, never away");
                Require(worst <= 160, "pathLine: the exposed trail stays within the bounded buffer");
            }
        }

        // 基地爬高：队友在基地外的地面，主人在基地里高处的平台上，只能踩着平台一级级跳上去。
        // 所有者 2026-12-11 实机截图：这种最简单的"我在上他在下"在上一版能跳上去，本轮改动后不行。
        private static void ClimbPlatformLadder(object host, object profiles, Player human)
        {
            const int ground = 70, lowerFloor = 57, topFloor = 50, ladder = 62;
            const float x = 50 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-ladder", x, ground, () =>
            {
                Fill(30, 110, ground, TileID.Stone);
                for (int row = ground - 3; row > topFloor; row -= 3) Fill(ladder, ladder, row, TileID.Platforms);
                Fill(ladder + 1, 90, lowerFloor, TileID.Platforms);
                Fill(ladder + 1, 90, topFloor, TileID.Platforms);
            }))
            {
                human.Bottom = new Vector2(75 * 16 + 8, topFloor * 16);
                human.velocity = Vector2.Zero;
                bool reached = false;
                int tick = 0;
                var trace = new System.Text.StringBuilder();
                for (; tick < 900 && !reached; tick++)
                {
                    run.StepOwner(Vector2.Zero);
                    SettleRoutes(host);
                    if (tick % 30 == 0) trace.Append(FormattableString.Invariant($"[{tick}:{run.Body.Center.X:F0},{run.Body.Bottom.Y:F0}]"));
                    reached = Math.Abs(run.Body.Center.X - human.Center.X) <= 48f &&
                        Math.Abs(run.Body.Bottom.Y - human.Bottom.Y) <= 24f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT ladder reached={reached} tick={tick} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom}"));
                Console.WriteLine("INSTINCT ladder trace " + trace);
                Require(reached, "ladder: the companion climbs a platform ladder to an owner high inside the base");
            }
        }

        // 主人在顶层来回走、时不时跳一下，队友照样得爬上来。
        // 主人一挪动，队友跳到一半就会被重新决定：按住跳的阶段不能被掐断（否则永远是"点一下"的高度），
        // 半空也不能为了追主人左右乱拐（否则踩不上一格宽的平台）。
        private static void ClimbPlatformLadderMovingOwner(object host, object profiles, Player human)
        {
            const int ground = 70, lowerFloor = 57, topFloor = 50, ladder = 62;
            const float x = 50 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-ladder-move", x, ground, () =>
            {
                Fill(30, 110, ground, TileID.Stone);
                for (int row = ground - 3; row > topFloor; row -= 3) Fill(ladder, ladder, row, TileID.Platforms);
                Fill(ladder + 1, 90, lowerFloor, TileID.Platforms);
                Fill(ladder + 1, 90, topFloor, TileID.Platforms);
            }))
            {
                const float left = 72 * 16 + 8, right = 80 * 16 + 8;
                float ownerX = 75 * 16 + 8, ownerY = topFloor * 16;
                int direction = 1;
                bool reached = false;
                int tick = 0;
                var trace = new System.Text.StringBuilder();
                for (; tick < 1500 && !reached; tick++)
                {
                    if (tick % 64 == 0) direction = -direction;
                    float vx = direction * 2f;
                    if (ownerX + vx > right || ownerX + vx < left) vx = 0f;
                    ownerX += vx;
                    // 每 120 帧跳一下：10 帧升 40 像素、10 帧落回。
                    int phase = tick % 120;
                    float hop = phase < 10 ? phase * 4f : phase < 20 ? (20 - phase) * 4f : 0f;
                    float nextY = topFloor * 16 - hop;
                    float vy = nextY - ownerY;
                    ownerY = nextY;
                    human.Bottom = new Vector2(ownerX, ownerY);
                    run.StepOwner(new Vector2(vx, vy));
                    SettleRoutes(host);
                    if (tick % 30 == 0) trace.Append(FormattableString.Invariant($"[{tick}:{run.Body.Center.X:F0},{run.Body.Bottom.Y:F0}]"));
                    // 站上顶层、离主人 48 像素以内算到；主人跳起来的那几帧不算。
                    reached = Math.Abs(run.Body.Bottom.Y - topFloor * 16) < 2f && Math.Abs(run.Body.velocity.Y) < .25f &&
                        Math.Abs(run.Body.Center.X - human.Center.X) <= 48f;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT ladderMoving reached={reached} tick={tick} bottom={run.Body.Bottom.Y:F1} x={run.Body.Center.X:F1} owner={human.Bottom}"));
                Console.WriteLine("INSTINCT ladderMoving trace " + trace);
                Require(reached, "ladderMoving: the companion climbs the platform ladder while its owner walks and hops on the top floor");
            }
        }

        // 紧急避险时起跳必须是完整的一跳：原版要求按住阶段每一帧都按着跳，
        // 避险分支只在"站在地上"的那一帧按一下，身体一离地就不按了，于是每次避险都只是"点一下"的高度。
        private static void ThreatDodgeJumpsFully(object host, object profiles, Player human)
        {
            const int ground = 70;
            const float x = 60 * 16 + 8;
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "instinct-threat", x, ground, () =>
                Fill(30, 110, ground, TileID.Stone)))
            {
                // 主人离得远：没有威胁时身体只会朝主人走。
                human.Bottom = new Vector2(50 * 16 + 8, ground * 16);
                human.velocity = Vector2.Zero;
                // 一只不动的敌对飞行怪贴在身体右侧：威胁就在身边，往上跳比原地更安全。
                int slot = Array.FindIndex(Main.npc, npc => npc == null || !npc.active);
                NPC original = slot >= 0 ? Main.npc[slot] : null;
                var owl = new NPC();
                owl.SetDefaults(NPCID.Harpy);
                owl.active = true;
                owl.position = new Vector2(x + 12f, ground * 16 - 40f);
                owl.velocity = Vector2.Zero;
                if (slot >= 0) Main.npc[slot] = owl;
                float highest = float.MaxValue;
                bool jumped = false;
                try
                {
                    for (int tick = 0; tick < 120; tick++)
                    {
                        run.StepOwner(Vector2.Zero);
                        if (run.Body.controlJump) jumped = true;
                        if (run.Body.Bottom.Y < highest) highest = run.Body.Bottom.Y;
                    }
                }
                finally
                {
                    if (slot >= 0) { owl.active = false; Main.npc[slot] = original; }
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"INSTINCT threat jumped={jumped} highest={highest:F1} floor={ground * 16} x={run.Body.Center.X:F1}"));
                Require(jumped, "threat: an imminent threat beside the companion makes it jump away");
                // 正常重力下满跳约 96 像素；只按一帧只有 31 像素左右。
                Require(highest < ground * 16 - 80f, "threat: the dodge is a full jump, not a one-frame tap");
            }
        }

        private static PropertyInfo PredictionsProperty(object host) =>
            host.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionNativeContact")
                ?.GetProperty("Predictions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private static int ReadPredictions(PropertyInfo property) =>
            property == null ? -1 : (int)property.GetValue(null);

        private static PropertyInfo PlannerProperty(object host, string name) =>
            host.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionRoutePlanner")
                ?.GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private static int PlannerValue(object host, string name)
        {
            var property = PlannerProperty(host, name);
            return property == null ? -1 : (int)property.GetValue(null);
        }

        // 路线层在后台线程里算。测试跑的是真实的后台路径，但每帧先等它算完再继续，
        // 免得整段循环跑得比线程调度还快、把结果随机延后；等待有上限，超时按原样继续。
        private static void SettleRoutes(object host)
        {
            var busy = PlannerProperty(host, "Busy");
            if (busy == null) return;
            var watch = Stopwatch.StartNew();
            while ((bool)busy.GetValue(null) && watch.ElapsedMilliseconds < 2000) Thread.Sleep(1);
        }

        private static void Fill(int start, int end, int y, ushort type)
        {
            for (int x = start; x <= end; x++)
            {
                Tile tile = Main.tile[x, y];
                tile.active(true); tile.type = type;
                if (type == TileID.Platforms) tile.frameX = tile.frameY = 0;
            }
        }
    }
}
