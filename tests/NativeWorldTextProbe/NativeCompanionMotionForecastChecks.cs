using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    // 第 0 步（Issue #203）：验证"逐帧预演 = 真实执行"这个地基。本文件只做验证，不写产品代码。
    //
    // 真实队友身体按脚本按键跑，逐帧记录帧初/帧末状态，然后做两种比较：
    //   单帧  ：从真实帧初状态推一帧，和真实帧末比。证明"这一步的规则和碰撞顺序"是对的。
    //   连续  ：只从第 0 帧的真实状态出发，之后完全用模型自己推出来的状态接着往下算，
    //           和真实轨迹逐帧比，最后比落点。这才是"预演一串按键到落点"真正要的东西，
    //           因为它会把 pos/vel/jump/releaseJump/stairFall 这些模型自己拥有的状态一起带着走。
    //
    // 原版顺序（Player.Update，1.4.6.2 反编译源码逐行核对）：
    //   HorizontalMovement → JumpMovement → 重力与 maxFallSpeed 钳制 → SlopeDownMovement
    //   → StepDown/StepUp → DryCollision（TileCollision）→ SlopingCollision → Collision.up 时 velocity.Y=0.01f。
    // 预演直接调用原版 Collision 静态函数，但它们会改 Collision 的临时状态，
    // 所以每次推算前后都保存还原（与产品接缝 CompanionCollisionScope 同一组字段）。
    //
    // 灵敏度对照：同一套连续推演，但故意不加重力。它必须明显偏离，
    // 否则说明这套比较测不出错（假绿）。
    internal static class NativeCompanionMotionForecastChecks
    {
        private const int Floor = 60;
        // "差在几像素以内才继续"的门槛。先把实测数字全部打印出来，再按这个门槛判定。
        private const float Tolerance = 2f;

        private struct Keys
        {
            internal bool Left, Right, Jump, Down, Up;
            // 每个工厂都写全五个字段：项目把"从未赋值"当错误（CS0649），只写部分字段会编译失败。
            internal static Keys None => new Keys { Left = false, Right = false, Jump = false, Down = false, Up = false };
            internal static Keys Rightward => new Keys { Left = false, Right = true, Jump = false, Down = false, Up = false };
            internal static Keys Downward => new Keys { Left = false, Right = false, Jump = false, Down = true, Up = false };
            internal static Keys Jumping => new Keys { Left = false, Right = false, Jump = true, Down = false, Up = false };
        }

        // 快照分两类字段：
        //   模型拥有的状态（Pos/Vel/JumpCount/ReleaseJump/StairFall）——连续推演时由模型自己往后带；
        //   身体与装备参数（尺寸、重力、速度上限、是否在轨道上……）——连续推演时按每帧真实值读，
        //   因为预演本来就会读当前身体的这些参数。
        private struct Snap
        {
            internal Vector2 Pos, Vel;
            internal bool Down, Up, Jump, Left, Right;
            internal bool StairFall, ReleaseJump, Sliding, OnWrongGround, OnTrack, IsRidingTracks, WaterWalk;
            // 重力与下落上限每帧由原版按"上一帧液体状态 + 帧初海拔"重算（Player.cs 24543-24616 与 24846-24868），
            // 沿用上一帧末的值会在海拔变化的那一帧算错——实测 edge 场景就是这样差出 3 像素的。
            internal bool Wet, HoneyWet, Merman, Trident, LavaWet, ShimmerWet, Shimmering, VortexDebuff, DownDash, PortalPhysics;
            internal int JumpCount, Width, Height, Grapple, Carpet, JumpHeight, DashDelay;
            internal float GravDir, Gravity, MaxFall, JumpSpeed, MaxRun, RunAcc, RunSlow, AccRun, StepSpeed, GfxOffY;

            internal static Snap Capture(Player body) => new Snap
            {
                Pos = body.position,
                Vel = body.velocity,
                Down = body.controlDown,
                Up = body.controlUp,
                Jump = body.controlJump,
                Left = body.controlLeft,
                Right = body.controlRight,
                StairFall = body.stairFall,
                ReleaseJump = body.releaseJump,
                Sliding = body.sliding,
                OnWrongGround = body.onWrongGround,
                OnTrack = body.onTrack,
                IsRidingTracks = body.IsRidingTracks,
                WaterWalk = body.waterWalk || body.waterWalk2,
                Wet = body.wet,
                HoneyWet = body.honeyWet,
                Merman = body.merman,
                Trident = body.trident,
                LavaWet = body.lavaWet,
                ShimmerWet = body.shimmerWet,
                Shimmering = body.shimmering,
                VortexDebuff = body.vortexDebuff,
                DownDash = body.isPerformingJump_DownDash,
                PortalPhysics = body.PortalPhysicsEnabled,
                JumpCount = body.jump,
                Width = body.width,
                Height = body.height,
                Grapple = body.grappling[0],
                Carpet = body.carpetFrame,
                JumpHeight = Player.jumpHeight,
                DashDelay = body.dashDelay,
                GravDir = body.gravDir,
                Gravity = body.gravity,
                MaxFall = body.maxFallSpeed,
                JumpSpeed = Player.jumpSpeed,
                MaxRun = body.maxRunSpeed,
                RunAcc = body.runAcceleration,
                RunSlow = body.runSlowdown,
                AccRun = body.accRunSpeed,
                StepSpeed = body.stepSpeed,
                GfxOffY = body.gfxOffY,
            };
        }

        private sealed class Frame
        {
            internal Snap Pre, Post;
            internal Keys Input;
        }

        private struct Result
        {
            internal string Name;
            internal int Frames, Substepped, SingleWorst, RolloutWorst;
            internal float SinglePos, SingleVel, RolloutPos, RolloutVel, RolloutLast, ControlPos, ControlLast;
            internal Vector2 Start, End;
            internal float Top;
        }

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
            var results = new List<Result>();
            try
            {
                Main.maxTilesX = 160; Main.maxTilesY = 160;
                Main.rightWorld = 160 * 16; Main.bottomWorld = 160 * 16;
                Terraria.Initializers.WingStatsInitializer.Load();
                const float x = 60 * 16 + 8;

                // 站着不动：先确认模型在"什么都不发生"时也不漂。
                results.Add(Measure(host, profiles, human, "idle", x, Floor,
                    () => Fill(2, 118, Floor, TileID.Stone), _ => Keys.None, 40));
                // 平地走。
                results.Add(Measure(host, profiles, human, "flat", x, Floor,
                    () => Fill(2, 118, Floor, TileID.Stone), _ => Keys.Rightward, 60));
                // 按住跳几种时长：先空两帧让 releaseJump 为真，再按住 k 帧；跑够久让它落回地面。
                foreach (int hold in new[] { 1, 5, 10, 15, 20 })
                    results.Add(Measure(host, profiles, human, "jump" + hold, x, Floor,
                        () => Fill(2, 118, Floor, TileID.Stone),
                        tick => tick >= 2 && tick < 2 + hold ? Keys.Jumping : Keys.None, 220));
                // 穿平台：站在平台上按住下。
                results.Add(Measure(host, profiles, human, "platform", x, Floor - 4, () =>
                {
                    Fill(2, 118, Floor, TileID.Stone);
                    Fill(50, 80, Floor - 4, TileID.Platforms);
                }, tick => tick < 30 ? Keys.Downward : Keys.None, 120));
                // 走出边缘：一直往右，走出边缘后落到下层。
                results.Add(Measure(host, profiles, human, "edge", x, Floor, () =>
                {
                    Fill(2, 70, Floor, TileID.Stone);
                    Fill(2, 118, Floor + 6, TileID.Stone);
                }, _ => Keys.Rightward, 220));
                // 斜坡：向右抬升的整排斜坡砖。
                results.Add(Measure(host, profiles, human, "slope", x, Floor, () =>
                {
                    Fill(2, 118, Floor, TileID.Stone);
                    for (int column = 62; column <= 75; column++)
                    {
                        int top = Floor - 1 - (column - 62);
                        for (int row = top; row <= Floor; row++) Fill(column, column, row, TileID.Stone);
                        Require(WorldGen.SlopeTile(column, top, 2, true, true) && Main.tile[column, top].slope() == 2,
                            "slope: the ramp tile really is a right-rising slope");
                    }
                }, _ => Keys.Rightward, 120));
            }
            finally
            {
                Main.tile = originalTiles;
                Main.maxTilesX = oldWidth; Main.maxTilesY = oldHeight;
                Main.rightWorld = oldRight; Main.bottomWorld = oldBottom;
                human.position = ownerStart; human.velocity = ownerSpeed;
            }

            foreach (var result in results)
                Console.WriteLine(FormattableString.Invariant($"PREDICT {result.Name} frames={result.Frames} substep={result.Substepped} single: maxPos={result.SinglePos:F4}@{result.SingleWorst} maxVel={result.SingleVel:F4} rollout: maxPos={result.RolloutPos:F4}@{result.RolloutWorst} maxVel={result.RolloutVel:F4} last={result.RolloutLast:F4} control(noGravity): maxPos={result.ControlPos:F4} last={result.ControlLast:F4} | real: start=({result.Start.X:F1},{result.Start.Y:F1}) end=({result.End.X:F1},{result.End.Y:F1}) top={result.Top:F1}"));
            foreach (var result in results)
            {
                Require(result.Substepped == 0, result.Name + ": a frame needed native sub-stepping, which this model does not cover");
                Require(result.SinglePos <= Tolerance, result.Name + ": single-frame prediction diverges from the real body");
                Require(result.RolloutPos <= Tolerance, result.Name + ": chained rollout diverges from the real body");
                // 灵敏度对照只对真有腾空帧的场景要求：站着和纯走路时不加重力本来就不会偏离。
                if (result.Name.StartsWith("jump") || result.Name == "edge" || result.Name == "platform")
                    Require(result.ControlPos > Tolerance, result.Name + ": the no-gravity control did not diverge, so this comparison cannot detect errors");
            }
            Console.WriteLine("PREDICT all scenarios within " + Tolerance.ToString("F1") + " px");
        }

        private static Result Measure(object host, object profiles, Player human, string name, float x, int floor,
            Action terrain, Func<int, Keys> script, int frames)
        {
            using (var run = new NativeCompanionVerticalFollowChecks.Scenario(host, profiles, human, "predict-" + name, x, floor, terrain))
            using (var recorder = new Recorder(run.Body, script))
            {
                for (int tick = 0; tick < frames; tick++) run.StepOwner(Vector2.Zero);
                return recorder.Analyze(name);
            }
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

        // 脚本按键 + 逐帧记录。prefix 用低优先级，保证排在产品 PlayerBefore 之后、原始 Update 之前：
        // 宿主先把导航结果写进 controlX，这里再覆盖成脚本按键，物理看到的才是脚本。
        private sealed class Recorder : IDisposable
        {
            private static Player target;
            private static Func<int, Keys> script;
            private static int frame;
            private static readonly List<Frame> frames = new List<Frame>();
            private static Frame pending;
            private readonly Harmony hook;

            internal Recorder(Player body, Func<int, Keys> input)
            {
                target = body; script = input; frame = 0; frames.Clear(); pending = null;
                hook = new Harmony("JueMingR.Tests.Forecast." + Guid.NewGuid().ToString("N"));
                var update = AccessTools.Method(typeof(Player), "Update", new[] { typeof(int) });
                const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
                hook.Patch(update,
                    prefix: new HarmonyMethod(typeof(Recorder).GetMethod(nameof(Before), flags)) { priority = Priority.Low },
                    postfix: new HarmonyMethod(typeof(Recorder).GetMethod(nameof(After), flags)));
            }

            private static void Before(Player __instance)
            {
                if (!ReferenceEquals(__instance, target) || script == null) return;
                pending = new Frame { Pre = Snap.Capture(__instance), Input = script(frame) };
                __instance.controlLeft = pending.Input.Left;
                __instance.controlRight = pending.Input.Right;
                __instance.controlJump = pending.Input.Jump;
                __instance.controlDown = pending.Input.Down;
                __instance.controlUp = pending.Input.Up;
            }

            private static void After(Player __instance)
            {
                if (!ReferenceEquals(__instance, target) || script == null || pending == null) return;
                pending.Post = Snap.Capture(__instance);
                frames.Add(pending);
                pending = null;
                frame++;
            }

            internal Result Analyze(string name)
            {
                var result = new Result { Name = name, Frames = frames.Count, SingleWorst = -1, RolloutWorst = -1 };
                if (frames.Count == 0) { script = null; target = null; return result; }

                // 单帧：每帧都从真实帧初状态出发。
                for (int index = 0; index < frames.Count; index++)
                {
                    var item = frames[index];
                    Predict(item.Pre, item.Input, false, out var pos, out var vel, out _, out _, out _, out bool substepped);
                    if (substepped) { result.Substepped++; continue; }
                    float deltaPos = Vector2.Distance(pos, item.Post.Pos);
                    float deltaVel = Vector2.Distance(vel, item.Post.Vel);
                    if (deltaPos > result.SinglePos) { result.SinglePos = deltaPos; result.SingleWorst = index; }
                    if (deltaVel > result.SingleVel) result.SingleVel = deltaVel;
                }

                // 连续：只从第 0 帧真实状态出发，之后用模型自己的状态接着算。
                Rollout(false, ref result);
                Rollout(true, ref result);

                // 有偏差的场景把偏差帧的现场打出来，定位用；只打前若干帧，避免刷屏。
                if (result.SinglePos > 1e-4f || result.RolloutPos > 1e-4f) Diagnose(name);

                result.Start = frames[0].Pre.Pos;
                result.End = frames[frames.Count - 1].Post.Pos;
                result.Top = frames[0].Post.Pos.Y;
                foreach (var item in frames) if (item.Post.Pos.Y < result.Top) result.Top = item.Post.Pos.Y;
                script = null; target = null;
                return result;
            }

            private static void Rollout(bool skipGravity, ref Result result)
            {
                // 模型自己拥有的状态只从第 0 帧的真实值出发，之后一路用推演结果往后带。
                var carried = frames[0].Pre;
                for (int index = 0; index < frames.Count; index++)
                {
                    var item = frames[index];
                    // 身体与装备参数取这一帧的真实值（预演本来就会读当前身体的这些参数）。
                    var state = item.Pre;
                    state.Pos = carried.Pos;
                    state.Vel = carried.Vel;
                    state.StairFall = carried.StairFall;
                    state.JumpCount = carried.JumpCount;
                    state.ReleaseJump = carried.ReleaseJump;
                    Predict(state, item.Input, skipGravity, out var pos, out var vel, out bool stairFall, out int jump, out bool releaseJump, out bool substepped);
                    if (substepped) { result.Substepped++; return; }
                    float deltaPos = Vector2.Distance(pos, item.Post.Pos);
                    if (skipGravity)
                    {
                        if (deltaPos > result.ControlPos) result.ControlPos = deltaPos;
                        if (index == frames.Count - 1) result.ControlLast = deltaPos;
                    }
                    else
                    {
                        float deltaVel = Vector2.Distance(vel, item.Post.Vel);
                        if (deltaPos > result.RolloutPos) { result.RolloutPos = deltaPos; result.RolloutWorst = index; }
                        if (deltaVel > result.RolloutVel) result.RolloutVel = deltaVel;
                        if (index == frames.Count - 1) result.RolloutLast = deltaPos;
                    }
                    carried.Pos = pos;
                    carried.Vel = vel;
                    carried.StairFall = stairFall;
                    carried.JumpCount = jump;
                    carried.ReleaseJump = releaseJump;
                }
            }

            // 偏差现场：单帧与连续各打若干帧，带上模型拥有状态的真实值与推演值，便于对到具体分支。
            private static void Diagnose(string name)
            {
                int printed = 0;
                var carried = frames[0].Pre;
                for (int index = 0; index < frames.Count && printed < 24; index++)
                {
                    var item = frames[index];
                    Predict(item.Pre, item.Input, false, out var singlePos, out var singleVel, out _, out _, out _, out _);
                    float single = Vector2.Distance(singlePos, item.Post.Pos);

                    var state = item.Pre;
                    state.Pos = carried.Pos; state.Vel = carried.Vel; state.StairFall = carried.StairFall;
                    state.JumpCount = carried.JumpCount; state.ReleaseJump = carried.ReleaseJump;
                    Predict(state, item.Input, false, out var rollPos, out var rollVel, out bool stairFall, out int jump, out bool releaseJump, out _);
                    float roll = Vector2.Distance(rollPos, item.Post.Pos);
                    carried.Pos = rollPos; carried.Vel = rollVel; carried.StairFall = stairFall;
                    carried.JumpCount = jump; carried.ReleaseJump = releaseJump;

                    if (single <= 1e-4f && roll <= 1e-4f) continue;
                    printed++;
                    Console.WriteLine(FormattableString.Invariant($"DIAG {name} f={index} keys L{item.Input.Left}R{item.Input.Right}J{item.Input.Jump}D{item.Input.Down} real pre=({item.Pre.Pos.X:F2},{item.Pre.Pos.Y:F2}) v=({item.Pre.Vel.X:F3},{item.Pre.Vel.Y:F3}) stair={item.Pre.StairFall} jump={item.Pre.JumpCount} rel={item.Pre.ReleaseJump} g={item.Pre.Gravity:F3} maxFall={item.Pre.MaxFall:F2} post=({item.Post.Pos.X:F2},{item.Post.Pos.Y:F2}) v=({item.Post.Vel.X:F3},{item.Post.Vel.Y:F3}) stair={item.Post.StairFall} jump={item.Post.JumpCount} rel={item.Post.ReleaseJump} single=({singlePos.X:F2},{singlePos.Y:F2}) d={single:F3} roll=({rollPos.X:F2},{rollPos.Y:F2}) d={roll:F3} carriedStair={state.StairFall} carriedJump={state.JumpCount} carriedRel={state.ReleaseJump}"));
                }
            }

            public void Dispose() { hook.UnpatchAll(hook.Id); }
        }

        // 推算一帧。skipGravity 是灵敏度对照。
        private static void Predict(Snap pre, Keys keys, bool skipGravity, out Vector2 pos, out Vector2 vel,
            out bool stairFall, out int jump, out bool releaseJump, out bool substepped)
        {
            pos = pre.Pos; vel = pre.Vel; stairFall = pre.StairFall; jump = pre.JumpCount;
            releaseJump = pre.ReleaseJump;
            substepped = false;
            int gravDir = pre.GravDir >= 0f ? 1 : -1;

            // 帧初重算重力与下落上限：先按上一帧液体状态选基准，再按帧初位置的海拔缩放。
            // 液体分支里改 jumpHeight/jumpSpeed 的部分本模型没有重算——覆盖的场景没有液体。
            float gravity = Player.defaultGravity;
            float maxFall = pre.PortalPhysics ? 35f : 10f;
            if (!pre.Shimmering && pre.Wet && pre.DownDash)
            {
                gravity *= 0.85f;
                maxFall *= 0.85f;
            }
            else if (pre.ShimmerWet || pre.Shimmering)
            {
                if (pre.Shimmering) { gravity *= 0.9f; maxFall *= 0.9f; }
                else gravity = 0.15f;
            }
            else if (pre.Wet)
            {
                if (pre.HoneyWet) { gravity = 0.1f; maxFall = 3f; }
                else if (pre.Merman) { gravity = 0.3f; maxFall = 7f; }
                else if (pre.Trident && !pre.LavaWet) { gravity = keys.Up ? 0.1f : 0.25f; maxFall = keys.Up ? 2f : 6f; }
                else { gravity = 0.2f; maxFall = 5f; }
            }
            if (pre.VortexDebuff) gravity = 0f;
            maxFall += 0.01f;
            float worldSize = (float)Main.maxTilesX / 4200f;
            worldSize *= worldSize;
            float altitude = (float)((double)(pre.Pos.Y / 16f - (60f + 10f * worldSize)) / (Main.worldSurface / (Main.remixWorld ? 1.0 : 6.0)));
            if (Main.remixWorld) { if ((double)altitude < 0.1) altitude = 0.1f; }
            else if ((double)altitude < 0.25) altitude = 0.25f;
            if (altitude > 1f) altitude = 1f;
            gravity *= altitude;

            // HorizontalMovement：朴素情形（无坐骑、无风、无矿车、无冲刺）。
            if (keys.Left && vel.X > -pre.MaxRun)
            {
                if (vel.X > pre.RunSlow) vel.X -= pre.RunSlow;
                vel.X -= pre.RunAcc;
            }
            else if (keys.Left && vel.X > -pre.AccRun && pre.DashDelay >= 0)
            {
                if (vel.Y == 0f)
                {
                    if (vel.X > pre.RunSlow) vel.X -= pre.RunSlow;
                    vel.X -= pre.RunAcc * 0.2f;
                }
            }
            else if (keys.Right && vel.X < pre.MaxRun)
            {
                if (vel.X < -pre.RunSlow) vel.X += pre.RunSlow;
                vel.X += pre.RunAcc;
            }
            else if (keys.Right && vel.X < pre.AccRun && pre.DashDelay >= 0)
            {
                if (vel.Y == 0f)
                {
                    if (vel.X < -pre.RunSlow) vel.X += pre.RunSlow;
                    vel.X += pre.RunAcc * 0.2f;
                }
            }
            else if (vel.Y == 0f)
            {
                if (vel.X > pre.RunSlow) vel.X -= pre.RunSlow;
                else if (vel.X < -pre.RunSlow) vel.X += pre.RunSlow;
                else vel.X = 0f;
            }
            else
            {
                if (vel.X > pre.RunSlow * 0.5f) vel.X -= pre.RunSlow * 0.5f;
                else if (vel.X < -pre.RunSlow * 0.5f) vel.X += pre.RunSlow * 0.5f;
                else vel.X = 0f;
            }

            // JumpMovement：按住期间每帧把上升速度钉回起跳速度并消耗 jump 计数；起跳要求上一帧没按跳。
            if (keys.Jump)
            {
                if (jump > 0)
                {
                    if (vel.Y == 0f) jump = 0;
                    else { vel.Y = -pre.JumpSpeed * gravDir; jump--; }
                }
                else if ((pre.Sliding || vel.Y == 0f) && releaseJump)
                {
                    if (vel.Y == 0f || pre.Sliding)
                    {
                        vel.Y = -pre.JumpSpeed * gravDir;
                        jump = pre.JumpHeight;
                    }
                }
                releaseJump = false;
            }
            else
            {
                jump = 0;
                releaseJump = true;
            }

            // 重力与下落钳制。
            if (!skipGravity)
            {
                vel.Y += gravity * gravDir;
                if (gravDir == 1 && vel.Y > maxFall) vel.Y = maxFall;
            }

            using (SaveCollision())
            {
                // SlopeDownMovement。
                Vector4 down = Collision.WalkDownSlope(pos, vel, pre.Width, pre.Height, gravity * gravDir);
                pos = new Vector2(down.X, down.Y);
                vel = new Vector2(down.Z, down.W);

                // Update 里的 StepDown / StepUp（在 DryCollision 之前）。
                float stepSpeed = pre.StepSpeed, gfxOffY = pre.GfxOffY;
                if (vel.Y == gravity && !pre.IsRidingTracks)
                    Collision.StepDown(ref pos, ref vel, pre.Width, pre.Height, ref stepSpeed, ref gfxOffY, gravDir, pre.WaterWalk);
                if (gravDir == -1)
                {
                    if ((pre.Carpet != -1 || vel.Y <= gravity) && !keys.Up)
                        Collision.StepUp(ref pos, ref vel, pre.Width, pre.Height, ref stepSpeed, ref gfxOffY, gravDir, keys.Up);
                }
                else if ((pre.Carpet != -1 || vel.Y >= gravity) && !keys.Down && !pre.IsRidingTracks && pre.Grapple == -1)
                {
                    Collision.StepUp(ref pos, ref vel, pre.Width, pre.Height, ref stepSpeed, ref gfxOffY, gravDir, keys.Up);
                }

                // DryCollision：朴素情形走单次扫掠；速度超过 val 时原版会分片，本模型不覆盖，如实计数。
                bool fallThrough = keys.Down;
                float val = 16f;
                val = Math.Min(val, pre.Width - 0.5f);
                val = Math.Min(val, pre.Height - 0.5f);
                if (vel.Length() > val)
                {
                    substepped = true;
                    return;
                }
                vel = TileCollision(pos, vel, pre.Width, pre.Height, fallThrough, false, gravDir, pre.OnTrack);
                if (Collision.up && gravDir == 1) jump = 0;
                pos += vel;

                // SlopingCollision。
                if (keys.Down || pre.Grapple >= 0 || gravDir == -1) stairFall = true;
                Vector4 slope = Collision.SlopeCollision(pos, vel, pre.Width, pre.Height, gravity, stairFall);
                if (Collision.stairFall) stairFall = true;
                else if (!fallThrough) stairFall = false;
                pos = new Vector2(slope.X, slope.Y);
                vel = new Vector2(slope.Z, slope.W);

                // Update 收尾：站在地上时把下落速度钉成 0.01f。
                if (gravDir == 1 && Collision.up)
                {
                    vel.Y = 0.01f;
                    jump = 0;
                }
            }
        }

        // 与 Player.TileCollision 相同的参数形状（含轨道时的身高修正与 hoik 判定）。
        private static Vector2 TileCollision(Vector2 pos, Vector2 vel, int width, int height, bool fallThrough,
            bool ignorePlats, int gravDir, bool onTrack)
        {
            int num = height;
            if (onTrack) num -= 10;
            bool small = width <= 16 || num <= 16;
            return Collision.TileCollision(pos, vel, width, num, fallThrough, ignorePlats, gravDir,
                ignoreDoors: false, ignoreAetheriumPlatforms: false, !small);
        }

        // 必须走带参构造：结构体的 new S() 会把所有字段清零，保存的就不是当前碰撞状态了。
        private static CollisionScope SaveCollision() => new CollisionScope(true);

        private readonly struct CollisionScope : IDisposable
        {
            private readonly bool up, down, stair, fall, slope, honey, shimmer, mine;

            private CollisionScope(bool up, bool down, bool stair, bool fall, bool slope, bool honey, bool shimmer, bool mine)
            {
                this.up = up; this.down = down; this.stair = stair; this.fall = fall;
                this.slope = slope; this.honey = honey; this.shimmer = shimmer; this.mine = mine;
            }

            internal CollisionScope(bool capture) : this(Collision.up, Collision.down, Collision.stair,
                Collision.stairFall, Collision.sloping, Collision.honey, Collision.shimmer, Collision.landMine) { }

            public void Dispose()
            {
                Collision.up = up;
                Collision.down = down;
                Collision.stair = stair;
                Collision.stairFall = fall;
                Collision.sloping = slope;
                Collision.honey = honey;
                Collision.shimmer = shimmer;
                Collision.landMine = mine;
            }
        }
    }
}
