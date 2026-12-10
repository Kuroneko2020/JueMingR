using System;
using System.Collections.Generic;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 导航器：目标理解（主人是否在起跳/空中、到达判定）与安全（防摔、紧急避险、钩爪救生）留在这一层；
    // "具体怎么走"只由 CompanionStepSelector 一套判断决定，路线搜索只提供子目标、不再自己出按键。
    //
    // 为什么这样拆：之前本能层和路线接管各有一套"能不能走/够不够得着"，互相否决，
    // 结果是简单的事也变得犹豫。现在只有一套打分，路线只给方向。
    internal sealed class CompanionNavigator
    {
        private const int RouteCooldown = 45;
        private const int RouteAbandonFrames = 90;
        private const int RescueCooldown = 12;
        private const float GoalShift = 32f;
        private const float Deviation = 6f;
        private const int UnknownMargin = 24;
        private const float ConfirmAirborneFrames = 4;
        private const int IgnoreAirborneFrames = 90;
        private const float JumpRiseSpeed = 3f;
        private const float GoalRiseSpeed = 3f;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
        private readonly CompanionRouteSearch routeSearch = new CompanionRouteSearch();
        private readonly CompanionStepSelector selector = new CompanionStepSelector();
        private CompanionStepSelector.Program program;
        private int programFrame;
        private List<CompanionRouteStep> route;
        private int routeIndex;
        private uint lastRouteRequest, routeProgressAt;
        private bool supported, hasGoal;
        private Vector2 lastGoal;
        private bool hasLastGoalY, chasingHeight;
        private float lastGoalY;
        private int sequence, ownerAirFrames;
        private uint lastRescue, lastDumpTick;
        private Point? awaitingCell;
        private string traceBranch = "none";

        internal bool PylonConfirmed => false;
        internal int PylonCandidates => 0;
        internal bool ActionCommitted => false;
        internal NavigationQueryStatus QueryStatus => NavigationQueryStatus.Idle;
        internal bool Supported => supported;
        internal bool TemporaryControl => false;
        // 迈步或净空查询踩到未加载区块时交出缺失格，宿主据此请求地形。
        internal Point? AwaitingCell => awaitingCell;
        internal Point? AwaitingRouteCell => null;
        internal bool HasBoundedFollowWait => false;

        internal bool TemporaryStandpointFailed(Vector2 feet) => false;
        internal CompanionNavigationProgress ReadTaskProgress(Vector2 feetGoal) => default;
        internal Vector2 DeliveredTravelAxis(CompanionMovementDelivery delivery, Vector2 feet) => Vector2.Zero;
        internal bool HasTaskPylonReceipt(Guid job, Point? source, Point? destination) => false;
        internal bool HasTaskPylonPending(Guid job, CompanionMobilityState native) => false;
        internal void CarryPylonReceipt(Guid previousJob, Guid nextJob) { }
        internal bool ObserveOwnerTrail(CompanionOwnerTrail trail, CompanionMobilityState native) => false;
        internal void OfferTemporaryControl(Vector2? feet, float spacing) { }
        internal void RecordDelivery(CompanionMovementDelivery delivery) { }
        internal void Observe(Player body, CompanionMobilityState native) => supported = CompanionNativeContact.ObservedSupport(body);

        // 位置突变（传送、换身体）后清掉所有与"当前位置"绑定的状态：预演和路线都从新位置重算。
        internal void ResetPosition()
        {
            program = default;
            programFrame = 0;
            route = null;
            routeIndex = 0;
            lastRescue = 0;
            hasLastGoalY = false;
            ownerAirFrames = 0;
            awaitingCell = null;
        }

        internal void IntentChanged(CompanionMobilityState native)
        {
            program = default;
            programFrame = 0;
            route = null;
            routeIndex = 0;
            hasLastGoalY = false;
        }

        internal bool TaskArrived(Player body, Vector2 goal)
        {
            var feet = CompanionNativeContact.Feet(body);
            return supported && Math.Abs(goal.X - feet.X) <= TaskArrivedHorizontal &&
                Math.Abs((goal.Y - feet.Y) * body.gravDir) <= TaskArrivedVertical;
        }

        internal bool WithinOwnerFollowBand(Player body)
        {
            var feet = CompanionNativeContact.Feet(body);
            return hasGoal && supported && Math.Abs(lastGoal.X - feet.X) <= FollowBandHorizontal &&
                Math.Abs((lastGoal.Y - feet.Y) * body.gravDir) <= FollowBandVertical;
        }

        internal CompanionMobilityFrame Decide(Player body, CompanionMobilityState native, Vector2 feetGoal, Vector2 targetVelocity,
            NavigationAcceptance desired, bool emergency, int threatDirection, bool ownerInAir, bool contactKnown,
            CompanionTravelMethod method, Point? source, Point? destination, Guid job, bool hasTravel, Point? missingSupportCell)
        {
            var frame = Idle();
            var state = native.Observed;
            awaitingCell = null;
            uint now = Main.GameUpdateCount;
#if DEBUG
            CompanionStepSelector.BeginTick();
#endif
            if (body.CCed || state.Controlled || !body.active || body.dead)
            {
                frame.Status = "停留";
                traceBranch = "cced";
                return frame;
            }

            var feet = CompanionNativeContact.Feet(body);
            lastGoal = feetGoal;
            hasGoal = true;
            float dx = feetGoal.X - feet.X;
            // 原版 Y 向下为正：身体比目标低时 rise 为正，即需要上升。
            float dy = (feet.Y - feetGoal.Y) * body.gravDir;
            int direction = Math.Abs(dx) > 2f ? Math.Sign(dx) : 0;
            // 主人是否正在起跳：既看速度，也看目标位置这一帧有没有突然升高。
            // 轨迹采样滞后一帧，只看速度会在主人起跳的头一两帧误判成"主人在高处"。
            float goalRise = hasLastGoalY ? (lastGoalY - feetGoal.Y) * body.gravDir : 0f;
            lastGoalY = feetGoal.Y;
            hasLastGoalY = true;
            bool ownerJumping = targetVelocity.Y * body.gravDir < -JumpRiseSpeed || goalRise > GoalRiseSpeed;
            // 主人空中时的高度差是否当真：刚离地或还在起跳上升都不当真，只跟水平；
            // 持续在空中且不再上升（真的在飞）才追高度；主人落地一律按真实高度差。
            if (!ownerInAir)
            {
                ownerAirFrames = 0;
                chasingHeight = !ownerJumping;
            }
            else
            {
                ownerAirFrames++;
                if (ownerAirFrames >= ConfirmAirborneFrames)
                    chasingHeight = ownerAirFrames >= IgnoreAirborneFrames && !ownerJumping;
            }
            if (!chasingHeight && dy > 0f) dy = 0f;

            // 钩爪救生之后一旦站稳就松钩；挂着时绝不能按跳，原版按下沿会拔掉全部钩爪。
            if (state.GrappleAttached && supported)
            {
                frame.Activation = CompanionMovementActivation.ReleaseHook;
                frame.Sequence = ++sequence;
                traceBranch = "hook";
                return frame;
            }

            // 紧急避险优先：被卡住时的挪动不能挡住逃生。
            if (emergency)
            {
                frame.Move = threatDirection != 0 ? threatDirection : direction;
                frame.Vertical = state.Wet ? -1 : 0;
                if (supported && CompanionFallSafety.CanJump(body, state, frame.Move)) frame.Jump = true;
                traceBranch = "emergency";
                return frame;
            }

            if (Math.Abs(dx) <= desired.Horizontal && Math.Abs(dy) <= desired.Vertical &&
                (!desired.RequiresStableSupport || supported))
            {
                frame.Status = "停留";
                program = default;
                programFrame = 0;
                traceBranch = "arrive";
                return frame;
            }

            // 液体：预演没有覆盖液体（重力与跳跃参数都不同），这里保持原有游动。
            if (state.Wet && !state.Shimmer)
            {
                frame.Move = direction;
                frame.Vertical = dy > 8f ? -1 : dy < -8f ? 1 : 0;
                traceBranch = "wet";
                return frame;
            }

            // 未加载地形：停在已加载区域边上等宿主请求地形，不走进未知区域（客机行为不变）。
            var unknown = WorldTileKnowledge.FirstUnknownSection(new Rectangle(
                (int)(feet.X / 16f) - UnknownMargin, (int)(feet.Y / 16f) - UnknownMargin,
                UnknownMargin * 2 + 1, UnknownMargin * 2 + 1));
            if (unknown.HasValue)
            {
                awaitingCell = unknown;
                frame.Status = "停留";
                traceBranch = "unknown";
                return frame;
            }

            // 路线只给方向：子目标来自路线，怎么走过去由现选层决定。
            Vector2 goal = feetGoal;
            if (route != null)
            {
                AdvanceRoute(feet, now);
                if (route != null) goal = route[routeIndex].Feet;
            }
            else if (!chasingHeight)
            {
                // 主人刚起跳或还在上升时不追高度：把目标高度压到当前脚点，只跟水平。
                // 否则主人随便跳一下，队友就会跟着起跳。
                goal.Y = feet.Y;
            }

            bool decide = program.Length == 0 || programFrame >= program.Length ||
                Vector2.DistanceSquared(goal, program.Goal) > GoalShift * GoalShift ||
                (program.Predicted != null && programFrame < program.Length &&
                 Vector2.DistanceSquared(body.position, program.Predicted[programFrame]) > Deviation * Deviation);
            if (decide)
            {
                selector.Choose(body, state, feet, goal, supported, desired, route == null, out program);
                programFrame = 0;
                traceBranch = route != null ? "select-route" : "select";
            }

            var input = CompanionStepSelector.InputAt(program, programFrame);
            frame.Move = input.Left ? -1 : input.Right ? 1 : 0;
            frame.Jump = input.Jump;
            frame.Drop = input.Down;
            programFrame++;

            // 空中致命下落：优先钩爪，否则用翅膀/火箭靴/二段跳自救。
            if (body.velocity.Y * body.gravDir > 0f && now - lastRescue >= RescueCooldown &&
                CompanionFallSafety.FallingIsFatal(body))
                TryRescue(body, state, ref frame);

            // 连续没进展才唤醒一次路线搜索，给现选层一个子目标；能走就走仍然优先。
            if (route == null && supported && selector.NoProgressDecisions >= 2 &&
                now - lastRouteRequest >= RouteCooldown)
            {
                lastRouteRequest = now;
                if (routeSearch.TryFind(body, state, feetGoal, now, out var found))
                {
                    route = found;
                    routeIndex = 0;
                    routeProgressAt = now;
                }
                else if (now - lastDumpTick > 300)
                {
                    lastDumpTick = now;
                    CompanionNavTrace.DumpTerrain(body, feetGoal, now, "no-route");
                }
            }

            RecordFrame(body, state, feet, feetGoal, now, frame, ownerInAir, targetVelocity, dx, dy);
#if DEBUG
            CompanionStepSelector.EndTick();
#endif
            return frame;
        }

        // 路线只当子目标用：走到当前节点附近就推进到下一个；长时间没进展就放弃这条路线并记住这条边走不通。
        private void AdvanceRoute(Vector2 feet, uint now)
        {
            if (routeIndex < route.Count)
            {
                var step = route[routeIndex].Feet;
                if (Math.Abs(step.X - feet.X) <= 12f && Math.Abs(step.Y - feet.Y) <= 16f)
                {
                    routeIndex++;
                    routeProgressAt = now;
                }
            }
            if (routeIndex >= route.Count) { route = null; return; }
            if (now - routeProgressAt > RouteAbandonFrames)
            {
                var origin = routeIndex > 0 ? route[routeIndex - 1].Feet : feet;
                routeSearch.Block(origin, route[routeIndex].Feet, now);
                route = null;
            }
        }

        // 走出边缘与空中自救的致命判定都在 CompanionFallSafety；这里只负责把自救手段接出去。
        private void TryRescue(Player body, CompanionMobilitySnapshot state, ref CompanionMobilityFrame frame)
        {
            lastRescue = Main.GameUpdateCount;
            var hook = body.QuickGrapple_GetItemToUse();
            if (hook != null && !hook.IsAir && state.HookRange > 0f && !state.GrappleAttached &&
                !body.noItems && !body.cursed && !body.CCed && !state.HandBusy)
            {
                long reads = 0;
                var contact = SmartFallGeometry.Contact(body, ref reads);
                // 扫不到落点时钩爪规划拿不到可用窗口，改用飞行或二段跳自救。
                if (contact.Found)
                {
                    var plan = rescueHook.Find(body, hook, contact, ref reads);
                    if (plan.Found)
                    {
                        frame.Activation = CompanionMovementActivation.Hook;
                        frame.WorldX = plan.Target.X;
                        frame.WorldY = plan.Target.Y;
                        frame.Sequence = ++sequence;
                        frame.EmergencyHand = true;
                        return;
                    }
                }
            }
            if (CompanionFallSafety.CanRise(state)) frame.Jump = true;
        }

        // 逐帧诊断：位置、速度、按键、判断分支、路线与现选程序。合并前必须随 CompanionNavTrace 一起删除。
        private void RecordFrame(Player body, CompanionMobilitySnapshot state, Vector2 feet, Vector2 feetGoal, uint now,
            CompanionMobilityFrame frame, bool ownerInAir, Vector2 targetVelocity, float dx, float dy)
        {
            if (!CompanionNavTrace.Enabled) return;
            try
            {
                CompanionNavTrace.Record(string.Format(
                    "{0} {1} {2:F1} {3:F1} {4:F2} {5:F2} {6} {7:F1} {8:F1} {9:F1} {10:F1} {11} {12} {13} {14:F1} {15} {16} {17} {18} {19} {20} {21} {22} {23} {24} {25} {26} {27} {28} {29} {30} {31} {32}",
                    now, traceBranch, feet.X, feet.Y, body.velocity.X, body.velocity.Y, supported ? 1 : 0,
                    feetGoal.X, feetGoal.Y, dx, dy, chasingHeight ? 1 : 0, ownerAirFrames, ownerInAir ? 1 : 0, targetVelocity.Y,
                    route != null ? 1 : 0, routeIndex, route == null ? 0 : route.Count,
                    frame.Move, frame.Jump ? 1 : 0, frame.Drop ? 1 : 0, frame.Vertical,
                    (int)frame.Activation, frame.Sequence,
                    body.controlLeft ? 1 : 0, body.controlRight ? 1 : 0, body.controlDown ? 1 : 0,
                    body.controlJump ? 1 : 0, state.GrappleAttached ? 1 : 0, awaitingCell.HasValue ? 1 : 0,
                    selector.NoProgressDecisions, program.Length, programFrame));
            }
            catch { CompanionNavTrace.Disable(); }
        }

        private static CompanionMobilityFrame Idle() => new CompanionMobilityFrame
        {
            ActionId = 0,
            Move = 0,
            Vertical = 0,
            Dash = 0,
            Jump = false,
            Drop = false,
            EmergencyHand = false,
            TemporaryGoal = false,
            Activation = CompanionMovementActivation.None,
            WorldX = 0f,
            WorldY = 0f,
            PylonSource = null,
            ItemSlot = 0,
            Sequence = 0,
            MountTypePlusOne = 0,
            DoorPass = 0,
            DoorFamily = CompanionDoorFamily.None,
            // 状态栏与宿主消费方要求非空：移动中沿用既有文案，停留与被控时改为"停留"。
            Status = "跟随中"
        };
    }
}
