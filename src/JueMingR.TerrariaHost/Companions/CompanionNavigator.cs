using System;
using System.Collections.Generic;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 跟随用本能层：能走就走、遇坎本地试跳、卡住先退两步再换向。
    // 本能层走不通时才唤醒一次有界搜索；路线接管移动（含空中），按计划落点走。
    // 不做路线证明；判不出来时退两步换向再试，不允许永久站着。
    // 离开地面前是否致命由智能防摔判定，有可用的空中自救手段时直接放行。
    // 长距离绕行、开门、晶塔等由后续实现接入。
    internal sealed class CompanionNavigator
    {
        private const int StallWindow = 10;
        private const int StallChecksBeforeUnstick = 2;
        private const int UnstickFrames = 24;
        private const int UnstickBackFrames = 10;
        private const int RescueCooldown = 12;
        private const int JumpInterval = 20;
        private const int RouteCooldown = 45;
        private const int RouteAbandonFrames = 45;
        private const float StallProgress = 2f;
        private const float HeadRoom = 16f;
        private const float JumpRiseSpeed = 3f;
        private const float GoalRiseSpeed = 3f;
        private const int ConfirmAirborneFrames = 4;
        private const int IgnoreAirborneFrames = 90;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
        private readonly CompanionRouteSearch routeSearch = new CompanionRouteSearch();
        private List<CompanionRouteStep> route;
        private int routeIndex, stalledTicks, noRouteTicks;
        private string traceBranch = "none";
        private bool traceBlocked, traceEdge, traceSafety, traceSearched, traceFound;
        private Vector2 lastProgressFeet;
        // 这条路线的起点：搜索开始时身体所在的位置，第一步的前提以它为准。
        private Vector2 routeOrigin;
        private uint lastDumpTick;
        private uint lastRouteRequest, routeProgressAt;
        private bool supported, hasGoal, jumpHolding, hasLastGoalY, chasingHeight, jumpHeldLastFrame;
        private Vector2 lastGoal, lastStallFeet;
        private float lastGoalY;
        private int stuckChecks, sequence, ownerAirFrames, unstickDirection;
        private uint lastStallCheck, unstickUntil, lastRescue, lastJumpFrame;
        private Point? awaitingCell;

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

        // 位置突变（传送、换身体）后清掉所有与"当前位置"绑定的状态。
        internal void ResetPosition()
        {
            stuckChecks = 0;
            unstickUntil = 0;
            lastRescue = 0;
            lastJumpFrame = 0;
            lastStallCheck = 0;
            jumpHolding = false;
            jumpHeldLastFrame = false;
            hasLastGoalY = false;
            ownerAirFrames = 0;
            awaitingCell = null;
        }

        internal void IntentChanged(CompanionMobilityState native)
        {
            stuckChecks = 0;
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
            if (body.CCed || state.Controlled || !body.active || body.dead)
            {
                frame.Status = "停留";
                traceBranch = "cced";
                RecordFrame(body, state, CompanionNativeContact.Feet(body), feetGoal, now, frame, ownerInAir, targetVelocity, 0f, 0f);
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
            // 连续几帧都报在空中才算离地，避免平台上的状态抖动让它忽跳忽停。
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
                RecordFrame(body, state, feet, feetGoal, now, frame, ownerInAir, targetVelocity, dx, dy);
                return frame;
            }

            // 紧急避险优先于脱困：被卡住的退避不能挡住逃生。
            if (emergency)
            {
                frame.Move = threatDirection != 0 ? threatDirection : direction;
                frame.Vertical = state.Wet ? -1 : 0;
                if (supported && JumpAllowed(now) && CompanionFallSafety.CanJump(body, state, frame.Move))
                    frame.Jump = !jumpHeldLastFrame;
                jumpHeldLastFrame = frame.Jump;
                traceBranch = "emergency";
                RecordFrame(body, state, feet, feetGoal, now, frame, ownerInAir, targetVelocity, dx, dy);
                return frame;
            }

            if (now < unstickUntil)
            {
                // 一直朝远离障碍的方向走：不按跳，也不走下会摔死的落差。
                int move = unstickDirection;
                if (move != 0)
                {
                    if (CompanionTerrain.TryStride(body, move, out var retreat))
                    {
                        if (!retreat.Ground && !CompanionFallSafety.CanWalkOff(body, state, retreat.Position)) move = 0;
                    }
                    else
                    {
                        awaitingCell = retreat.MissingCell;
                        move = 0;
                    }
                }
                frame.Move = move;
                jumpHolding = false;
                jumpHeldLastFrame = false;
                traceBranch = "unstick";
                RecordFrame(body, state, feet, feetGoal, now, frame, ownerInAir, targetVelocity, dx, dy);
                return frame;
            }

            if (Math.Abs(dx) <= desired.Horizontal && Math.Abs(dy) <= desired.Vertical &&
                (!desired.RequiresStableSupport || supported))
            {
                frame.Status = "停留";
                stuckChecks = 0;
                jumpHolding = false;
                jumpHeldLastFrame = false;
                traceBranch = "arrive";
                RecordFrame(body, state, feet, feetGoal, now, frame, ownerInAir, targetVelocity, dx, dy);
                return frame;
            }

            bool safetyBlocked = false;
            traceBlocked = traceEdge = false;
            traceSearched = traceFound = false;
            if (state.Wet && !state.Shimmer)
            {
                frame.Move = direction;
                frame.Vertical = dy > 8f ? -1 : dy < -8f ? 1 : 0;
            }
            else if (!supported)
            {
                traceBranch = "air";
                // 路线接管空中：水平方向按这一步的落点修正，不再朝主人漂移；
                // 也不再按住跳或为追高度再起跳——搜索的弧线是按单次起跳冲量扫出来的，
                // 多按跳会让实际落点远高于计划落点，整条路线随即作废。
                if (route != null && routeIndex < route.Count)
                {
                    float toLanding = route[routeIndex].Feet.X - feet.X;
                    frame.Move = Math.Abs(toLanding) > 2f ? Math.Sign(toLanding) : 0;
                    jumpHolding = false;
                }
                else
                {
                    frame.Move = direction;
                    bool rising = body.velocity.Y * body.gravDir < 0f;
                    if (!rising) jumpHolding = false;
                    // 上升期间按住跳才跳得高；钩爪挂着时不按，避免拔钩。
                    // 需要新的起跳（二段跳）时必须先松一帧，连续按住不会触发。
                    bool holdHeight = jumpHolding && rising && !CompanionFallSafety.CanFly(state);
                    bool wantRise = dy > 8f && CompanionFallSafety.CanRise(state) && !state.GrappleAttached;
                    if (holdHeight) frame.Jump = true;
                    else if (wantRise) frame.Jump = CompanionFallSafety.CanFly(state) || !jumpHeldLastFrame;
                }
                if (body.velocity.Y * body.gravDir > 0f && now - lastRescue >= RescueCooldown && CompanionFallSafety.FallingIsFatal(body))
                    TryRescue(body, state, ref frame);
            }
            else if (route != null && routeIndex < route.Count)
            {
                traceBranch = "route";
                // 路线接管移动：只复核这一步现在是否还成立，不再跑本能层的跳跃与防摔否决。
                if (!FollowRoute(body, state, feet, now, ref frame)) route = null;
            }
            else
            {
                traceBranch = "ground";
                frame.Move = direction;
                bool blocked = false, strideDescends = false, edgeAhead = false;
                Vector2 edgeFrom = body.position;
                if (direction != 0)
                {
                    if (CompanionTerrain.TryStride(body, direction, out var step))
                    {
                        if (step.Wall) blocked = true;
                        else if (!step.Ground) { edgeAhead = true; edgeFrom = step.Position; }
                        else strideDescends = (step.Position.Y - body.position.Y) * body.gravDir > .5f;
                    }
                    else
                    {
                        // 未加载区块：停在已加载区域边上等宿主请求地形，不走进未知区域。
                        awaitingCell = step.MissingCell;
                        frame.Move = 0;
                        safetyBlocked = true;
                    }
                }
                bool headRoom = blocked || dy > 16f ? CompanionTerrain.HasHeadRoom(body, HeadRoom) : false;
                // 目标在上方但飞行时间已耗尽时不跳：落地并松开跳才会回满飞行时间。
                bool wantJump = headRoom && (blocked ? JumpAllowed(now) : dy > 16f && !CompanionFallSafety.FlightSpent(state));
                if (wantJump)
                {
                    // 原版起跳要求按下沿：连续按住不会起跳，所以按住一帧后必须先松一帧。
                    frame.Jump = !jumpHeldLastFrame;
                    if (!CompanionFallSafety.CanJump(body, state, direction))
                    {
                        frame.Jump = false;
                        safetyBlocked = true;
                    }
                }
                // 目标在下方：顺地走能下降就只走；否则脚下是可穿平台才按"下"；
                // 都不是就走出边缘。两者都要先过防摔判定。
                else if (dy < -16f && !strideDescends)
                {
                    if (CompanionTerrain.TryDropThrough(body, out _) && CompanionFallSafety.CanDropThrough(body, state)) frame.Drop = true;
                    else safetyBlocked = true;
                }
                traceBlocked = blocked;
                traceEdge = edgeAhead;
                if (edgeAhead && !CompanionFallSafety.CanWalkOff(body, state, edgeFrom))
                {
                    frame.Move = 0;
                    safetyBlocked = true;
                }
            }

            if (frame.Jump && supported)
            {
                lastJumpFrame = now;
                jumpHolding = true;
            }
            else if (supported) jumpHolding = false;
            jumpHeldLastFrame = frame.Jump;
            // 本能层试不通时才唤醒一次有界搜索：能走就走仍然优先。
            if (route == null && supported && (safetyBlocked || stuckChecks > 0) && now - lastRouteRequest >= RouteCooldown)
            {
                lastRouteRequest = now;
                traceSearched = true;
                if (routeSearch.TryFind(body, state, feetGoal, now, out var found))
                {
                    route = found;
                    routeIndex = 0;
                    routeOrigin = feet;
                    routeProgressAt = now;
                    noRouteTicks = 0;
                    traceFound = true;
                }
                else
                {
                    noRouteTicks += RouteCooldown;
                    // 搜索找不到路的那一刻打印周围地形：这是它过不去的直接证据。
                    if (noRouteTicks >= 90 && now - lastDumpTick > 300)
                    {
                        lastDumpTick = now;
                        CompanionNavTrace.DumpTerrain(body, feetGoal, now, "no-route");
                    }
                }
            }
            traceSafety = safetyBlocked;
            if (Vector2.DistanceSquared(feet, lastProgressFeet) > 8f * 8f) { lastProgressFeet = feet; stalledTicks = 0; }
            else if (stalledTicks < 100000) stalledTicks++;
            RecordFrame(body, state, feet, feetGoal, now, frame, ownerInAir, targetVelocity, dx, dy);
            if (now - lastDumpTick > 30)
            {
                lastDumpTick = now;
                CompanionNavTrace.DumpTerrain(body, feetGoal, now, "periodic");
            }
            // 被安全判定挡住也算"想走却没动"，否则会永久站着。
            // 跟着路线走时不触发卡住退避：路线自带过期放弃，两边互相打断会让它原地打转。
            if (route == null) TrackStall(feet, frame.Move != 0 ? frame.Move : direction, frame.Move != 0 || safetyBlocked, now);
            return frame;
        }

        private bool JumpAllowed(uint now) => now - lastJumpFrame >= JumpInterval;

        // 逐帧诊断：位置、速度、按键、判断分支、路线与搜索结果。
        private void RecordFrame(Player body, CompanionMobilitySnapshot state, Vector2 feet, Vector2 feetGoal, uint now,
            CompanionMobilityFrame frame, bool ownerInAir, Vector2 targetVelocity, float dx, float dy)
        {
            if (!CompanionNavTrace.Enabled) return;
            try
            {
                CompanionNavTrace.Record(string.Format(
                    "{0} {1} {2:F1} {3:F1} {4:F2} {5:F2} {6} {7:F1} {8:F1} {9:F1} {10:F1} {11} {12} {13} {14:F1} {15} {16} {17} {18} {19} {20:F1} {21:F1} {22} {23} {24} {25} {26} {27} {28} {29} {30} {31} {32} {33} {34} {35} {36} {37} {38} {39} {40} {41} {42} {43} {44} {45}",
                    now, traceBranch, feet.X, feet.Y, body.velocity.X, body.velocity.Y, supported ? 1 : 0,
                    feetGoal.X, feetGoal.Y, dx, dy, chasingHeight ? 1 : 0, ownerAirFrames, ownerInAir ? 1 : 0, targetVelocity.Y,
                    traceBlocked ? 1 : 0, traceEdge ? 1 : 0, traceSafety ? 1 : 0,
                    route != null ? 1 : 0, routeIndex, route == null ? 0 : route.Count,
                    route != null && routeIndex < route.Count ? route[routeIndex].Feet.X : 0f,
                    route != null && routeIndex < route.Count ? route[routeIndex].Feet.Y : 0f,
                    routeSearch.LastSearchReachedGoal ? 1 : 0, routeSearch.LastSearchExhausted ? 1 : 0,
                    frame.Move, frame.Jump ? 1 : 0, frame.Drop ? 1 : 0, frame.Vertical,
                    (int)frame.Activation, frame.Sequence,
                    body.controlLeft ? 1 : 0, body.controlRight ? 1 : 0, body.controlUp ? 1 : 0, body.controlDown ? 1 : 0,
                    body.controlJump ? 1 : 0, body.controlDash ? 1 : 0,
                    now < unstickUntil ? 1 : 0, state.GrappleAttached ? 1 : 0, awaitingCell.HasValue ? 1 : 0,
                    stuckChecks, stalledTicks, traceSearched ? 1 : 0, traceFound ? 1 : 0,
                    routeSearch.LastNodeCount, routeSearch.LastPredictions));
            }
            catch { CompanionNavTrace.Disable(); }
        }

        // 跟路线：每帧只复核下一步现在是否还成立；不成立就把这条边记入失败记忆并放弃整条路线。
        private bool FollowRoute(Player body, CompanionMobilitySnapshot state, Vector2 feet, uint now, ref CompanionMobilityFrame frame)
        {
            var step = route[routeIndex];
            var origin = routeIndex > 0 ? route[routeIndex - 1].Feet : routeOrigin;
            float rdx = step.Feet.X - feet.X;
            float rdy = (feet.Y - step.Feet.Y) * body.gravDir;
            if (Math.Abs(rdx) <= 10f && Math.Abs(rdy) <= 14f)
            {
                routeIndex++;
                routeProgressAt = now;
                if (routeIndex >= route.Count) route = null;
                return true;
            }
            if (now - routeProgressAt > RouteAbandonFrames)
            {
                routeSearch.Block(origin, step.Feet, now);
                return false;
            }
            if (!StepStillValid(body, state, step, out int move))
            {
                // 前提依赖身体所在的位置：身体被带离这一步的起点时先走回起点再复核，
                // 站在起点上仍然不成立，才是这条边真的走不通。
                if (!TryReturnToOrigin(body, state, origin, feet, out move))
                {
                    routeSearch.Block(origin, step.Feet, now);
                    return false;
                }
                frame.Move = move;
                return true;
            }
            if (step.Move == CompanionRouteMove.Jump)
            {
                // 起跳只需要按下沿；升空后由路线接管空中，不再按住跳。
                frame.Move = move;
                frame.Jump = !jumpHeldLastFrame;
                return true;
            }
            frame.Move = move;
            if (step.Move == CompanionRouteMove.PlatformDrop && rdy < -8f) frame.Drop = true;
            return true;
        }

        // 走回这一步的起点：已经站在起点上（水平误差内）时返回 false，由调用方记失败边。
        private static bool TryReturnToOrigin(Player body, CompanionMobilitySnapshot state, Vector2 origin, Vector2 feet, out int move)
        {
            move = 0;
            float back = origin.X - feet.X;
            if (Math.Abs(back) <= 2f) return false;
            int direction = Math.Sign(back);
            if (!CompanionTerrain.TryStride(body, direction, out var stride)) return false;
            if (stride.Wall) return false;
            if (!stride.Ground && !CompanionFallSafety.CanWalkOff(body, state, stride.Position)) return false;
            move = direction;
            return true;
        }

        private static bool StepStillValid(Player body, CompanionMobilitySnapshot state, CompanionRouteStep step, out int move)
        {
            move = 0;
            float rdx = step.Feet.X - CompanionNativeContact.Feet(body).X;
            int direction = Math.Abs(rdx) > 2f ? Math.Sign(rdx) : 0;
            if (step.Move == CompanionRouteMove.Jump)
            {
                // 起跳只需要头顶有空间；落点摔不摔得死由搜索时的弧线扫掠判定。
                if (direction != 0 && !CompanionTerrain.HasHeadRoom(body, 16f)) return false;
                move = direction;
                return true;
            }
            if (step.Move == CompanionRouteMove.PlatformDrop)
            {
                if (!CompanionTerrain.TryDropThrough(body, out _) || !CompanionFallSafety.CanDropThrough(body, state)) return false;
                move = direction;
                return true;
            }
            if (direction == 0) return true;
            if (!CompanionTerrain.TryStride(body, direction, out var stride)) return false;
            if (stride.Wall) return false;
            if (!stride.Ground && !CompanionFallSafety.CanWalkOff(body, state, stride.Position)) return false;
            move = direction;
            return true;
        }

        // 走出边缘：落点必须摔不死。
        // 已经在致命下落里：优先钩爪，否则用翅膀/火箭靴/二段跳自救。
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
            if (CompanionFallSafety.CanRise(state)) frame.Jump = !jumpHeldLastFrame;
        }

        // 卡住只认"按着方向键但身体没动"。跟不上主人时身体在动，不算卡住。
        // 卡住只认"没有朝推进方向前进"：原地起跳有上下位移但没有水平进展，必须算卡住。
        private void TrackStall(Vector2 feet, int pushingDirection, bool pushing, uint now)
        {
            if (!pushing || pushingDirection == 0)
            {
                stuckChecks = 0;
                lastStallFeet = feet;
                lastStallCheck = now;
                return;
            }
            if (now - lastStallCheck < StallWindow) return;
            lastStallCheck = now;
            float progress = (feet.X - lastStallFeet.X) * pushingDirection;
            stuckChecks = progress < StallProgress ? stuckChecks + 1 : 0;
            lastStallFeet = feet;
            if (stuckChecks < StallChecksBeforeUnstick) return;
            stuckChecks = 0;
            unstickUntil = now + UnstickFrames;
            // 退避方向与上一次相反，避免每次都退同一侧。
            unstickDirection = pushingDirection != 0 ? -pushingDirection : (unstickDirection == 0 ? 1 : -unstickDirection);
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
