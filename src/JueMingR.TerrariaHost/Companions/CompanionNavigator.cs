using System;
using System.Collections.Generic;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 跟随用本能层：能走就走、遇坎本地试跳、卡住先退两步再换向。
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
        private const uint EscapeVerdictTicks = 300;
        private const float StallMoved = 2f;
        private const float HeadRoom = 16f;
        private const float JumpRiseSpeed = 3f;
        private const float GoalRiseSpeed = 3f;
        private const int ConfirmAirborneFrames = 4;
        private const int IgnoreAirborneFrames = 90;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
        private readonly CompanionRouteSearch routeSearch = new CompanionRouteSearch();
        private struct EscapeVerdict { internal uint Until; internal bool Ok; }
        private readonly Dictionary<long, EscapeVerdict> escapeVerdicts = new Dictionary<long, EscapeVerdict>();
        private List<CompanionRouteStep> route;
        private int routeIndex;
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
            if (body.CCed || state.Controlled || !body.active || body.dead)
            {
                frame.Status = "停留";
                return frame;
            }

            var feet = CompanionNativeContact.Feet(body);
            lastGoal = feetGoal;
            hasGoal = true;
            float dx = feetGoal.X - feet.X;
            // 原版 Y 向下为正：身体比目标低时 rise 为正，即需要上升。
            float dy = (feet.Y - feetGoal.Y) * body.gravDir;
            int direction = Math.Abs(dx) > 2f ? Math.Sign(dx) : 0;
            uint now = Main.GameUpdateCount;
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
                        if (!retreat.Ground)
                        {
                            // 退避同样不能走进只进不出的地方。
                            if (!CompanionFallSafety.CanWalkOff(body, state, retreat.Position) ||
                                !CompanionTerrain.TryEdgeLanding(body, move, out var retreatFeet) ||
                                !CanEscapeFrom(body, state, retreatFeet, feet, feetGoal, now, false)) move = 0;
                        }
                        else
                        {
                            var retreatCell = CompanionTerrain.FeetOf(body, retreat.Position);
                            if (CellKey(retreatCell) != CellKey(feet) &&
                                !CanEscapeFrom(body, state, retreatCell, feet, feetGoal, now, true)) move = 0;
                        }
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
                return frame;
            }

            if (Math.Abs(dx) <= desired.Horizontal && Math.Abs(dy) <= desired.Vertical &&
                (!desired.RequiresStableSupport || supported))
            {
                frame.Status = "停留";
                stuckChecks = 0;
                lastStallFeet = feet;
                jumpHolding = false;
                jumpHeldLastFrame = false;
                return frame;
            }

            bool safetyBlocked = false, traceBlocked = false, traceEdge = false;
            if (state.Wet && !state.Shimmer)
            {
                frame.Move = direction;
                frame.Vertical = dy > 8f ? -1 : dy < -8f ? 1 : 0;
            }
            else if (!supported)
            {
                // 空中横向移动同样可能把它带进只进不出的地方（例如站在边缘被判成没支撑）。
                frame.Move = direction != 0 && !AirMoveIsEscapable(body, state, feet, direction, feetGoal, now) ? 0 : direction;
                bool rising = body.velocity.Y * body.gravDir < 0f;
                if (!rising) jumpHolding = false;
                // 上升期间按住跳才跳得高；钩爪挂着时不按，避免拔钩。
                // 需要新的起跳（二段跳）时必须先松一帧，连续按住不会触发。
                bool holdHeight = jumpHolding && rising && !CompanionFallSafety.CanFly(state);
                bool wantRise = dy > 8f && CompanionFallSafety.CanRise(state) && !state.GrappleAttached;
                if (holdHeight) frame.Jump = true;
                else if (wantRise) frame.Jump = CompanionFallSafety.CanFly(state) || !jumpHeldLastFrame;
                if (body.velocity.Y * body.gravDir > 0f && now - lastRescue >= RescueCooldown && CompanionFallSafety.FallingIsFatal(body))
                    TryRescue(body, state, ref frame);
            }
            else if (route != null && routeIndex < route.Count)
            {
                // 路线接管移动：只复核这一步现在是否还成立，不再跑本能层的跳跃与防摔否决。
                if (!FollowRoute(body, state, feet, now, ref frame)) route = null;
            }
            else
            {
                frame.Move = direction;
                // 刹车距离预判：按当前速度再滑几帧的位置如果在危险边缘上，现在就主动反向刹车，
                // 只松键的话身体会带着速度滑下去。
                float brake = BrakeDistance(body, state);
                if (direction != 0 &&
                    !CompanionNativeContact.Supported(body, body.position + new Vector2(direction * brake, 0f), true) &&
                    (!CompanionTerrain.TryEdgeLanding(body, direction, brake, out var probeFeet) ||
                     !CanEscapeFrom(body, state, probeFeet, feet, feetGoal, now, false)))
                {
                    frame.Move = -direction;
                    safetyBlocked = true;
                }
                bool blocked = false, strideDescends = false, edgeAhead = false;
                Vector2 edgeFrom = body.position;
                if (direction != 0)
                {
                    if (CompanionTerrain.TryStride(body, direction, out var step))
                    {
                        if (step.Wall) blocked = true;
                        else if (!step.Ground) { edgeAhead = true; edgeFrom = step.Position; }
                        else
                        {
                            strideDescends = (step.Position.Y - body.position.Y) * body.gravDir > .5f;
                            // 走进新格子前确认从那里还出得来，否则宁可停下也不进只进不出的地方。
                            var destFeet = CompanionTerrain.FeetOf(body, step.Position);
                            if (CellKey(destFeet) != CellKey(feet) &&
                                !CanEscapeFrom(body, state, destFeet, feet, feetGoal, now, true))
                            {
                                frame.Move = 0;
                                safetyBlocked = true;
                            }
                        }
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
                    if (!CompanionFallSafety.CanJump(body, state, direction) ||
                        !CompanionTerrain.TryJumpLanding(body, state, direction, out var jumpFeet) ||
                        !CanEscapeFrom(body, state, jumpFeet, feet, feetGoal, now, false))
                    {
                        frame.Jump = false;
                        safetyBlocked = true;
                    }
                }
                // 目标在下方：顺地走能下降就只走；否则脚下是可穿平台才按"下"；
                // 都不是就走出边缘。两者都要先过防摔判定。
                else if (dy < -16f && !strideDescends)
                {
                    if (CompanionTerrain.TryDropThrough(body, out _) && CompanionFallSafety.CanDropThrough(body, state) &&
                        CompanionTerrain.TryDropLanding(body, out var dropFeet) &&
                        CanEscapeFrom(body, state, dropFeet, feet, feetGoal, now, false)) frame.Drop = true;
                    else safetyBlocked = true;
                }
                traceBlocked = blocked;
                traceEdge = edgeAhead;
                if (edgeAhead && (!CompanionFallSafety.CanWalkOff(body, state, edgeFrom) ||
                    !CompanionTerrain.TryEdgeLanding(body, direction, out var edgeFeet) ||
                    !CanEscapeFrom(body, state, edgeFeet, feet, feetGoal, now, false)))
                {
                    // 主动反向刹车：只松键时身体会带着速度滑下去。
                    frame.Move = direction != 0 && Math.Abs(body.velocity.X) > .5f ? -direction : 0;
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
                if (routeSearch.TryFind(body, state, feetGoal, now, out var found))
                {
                    route = found;
                    routeIndex = 0;
                    routeProgressAt = now;
                }
            }
            if ((now & 7) == 0)
            try
            {
                CompanionNavTrace.Record(string.Format(
                    "{0} {1:F0} {2:F0} {3} {4} {5} {6:F1} {7} {8} {9} {10} {11} {12} {13} {14} {15:F0} {16:F0} {17} {18} {19} {20} {21} {22} {23:F2} {24:F2}",
                    now, dx, dy, chasingHeight ? 1 : 0, ownerAirFrames, ownerInAir ? 1 : 0, targetVelocity.Y, supported ? 1 : 0,
                    traceBlocked ? 1 : 0, traceEdge ? 1 : 0, safetyBlocked ? 1 : 0, route != null ? 1 : 0, routeIndex, route == null ? 0 : route.Count,
                    routeSearch.LastSearchReachedGoal ? 1 : 0,
                    route != null && routeIndex < route.Count ? route[routeIndex].Feet.X : 0f, route != null && routeIndex < route.Count ? route[routeIndex].Feet.Y : 0f,
                    frame.Move, frame.Jump ? 1 : 0, frame.Drop ? 1 : 0, now < unstickUntil ? 1 : 0, state.GrappleAttached ? 1 : 0,
                    awaitingCell.HasValue ? 1 : 0, body.velocity.X, body.velocity.Y));
            }
            catch { CompanionNavTrace.Disable(); }
            // 被安全判定挡住也算"想走却没动"，否则会永久站着。
            TrackStall(feet, frame.Move != 0 ? frame.Move : direction, frame.Move != 0 || safetyBlocked, now);
            return frame;
        }

        private bool JumpAllowed(uint now) => now - lastJumpFrame >= JumpInterval;

        // 刹车距离：按身体实际减速能力估算（速度平方除以两倍减速度）。
        // 实测被动减速约为 runSlowdown 的两倍，高速时线性估算会严重低估。
        private static float BrakeDistance(Player body, CompanionMobilitySnapshot state)
        {
            float speed = Math.Abs(body.velocity.X);
            float deceleration = Math.Max(.05f, state.RunSlowdown) * 2f;
            return speed * speed / (2f * deceleration) + 16f;
        }

        private static long CellKey(Vector2 feet) =>
            ((long)(int)(feet.X / 8f) << 32) | (uint)(int)(feet.Y / 8f + 100000f);

        // 下落或走进新格子都是不可逆的：执行前必须确认从那里还能走到目标，或者还能回到原来的地方。
        // 只看"落点不摔死"不够——只进不出的地方就是这样把它困住的。
        private bool CanEscapeFrom(Player body, CompanionMobilitySnapshot state, Vector2 from, Vector2 origin,
            Vector2 goal, uint now, bool cheap)
        {
            long key = (((long)(int)(from.X / 8f) << 32) | (uint)(int)(from.Y / 8f + 100000f)) * 1000003L ^
                ((((long)(int)(origin.X / 8f) << 32) | (uint)(int)(origin.Y / 8f + 100000f)) * 31L +
                 (((long)(int)(goal.X / 8f) << 32) | (uint)(int)(goal.Y / 8f + 100000f)));
            if (escapeVerdicts.TryGetValue(key, out var verdict) && now < verdict.Until) return verdict.Ok;
            // 先用小预算判断；小预算说不出话时再用完整预算确认。
            // 只有搜索把能走的都走完、证明确实到不了，才算"出不来"；预算或窗口不够时放行。
            bool ok = cheap && Reaches(body, state, from, goal, now, 32, 160);
            bool proven = false;
            if (!ok)
            {
                ok = Reaches(body, state, from, goal, now, CompanionRouteSearch.MaxExpansions, CompanionRouteSearch.MaxPredictions);
                proven = routeSearch.LastSearchExhausted;
            }
            if (!ok)
            {
                ok = Reaches(body, state, from, origin, now, CompanionRouteSearch.MaxExpansions, CompanionRouteSearch.MaxPredictions);
                proven = proven && routeSearch.LastSearchExhausted;
            }
            if (!ok && !proven) ok = true;
            escapeVerdicts[key] = new EscapeVerdict { Until = now + EscapeVerdictTicks, Ok = ok };
            return ok;
        }

        private bool AirMoveIsEscapable(Player body, CompanionMobilitySnapshot state, Vector2 feet, int direction,
            Vector2 goal, uint now)
        {
            var velocity = new Vector2(direction * Math.Max(Math.Abs(body.velocity.X), 3f), body.velocity.Y);
            var landing = CompanionFallSafety.Sweep(body, body.position, velocity, false);
            if (!landing.Found) return true;
            var landingFeet = CompanionTerrain.FeetOf(body, new Vector2(landing.X, landing.Y));
            return CanEscapeFrom(body, state, landingFeet, feet, goal, now, true);
        }

        private bool Reaches(Player body, CompanionMobilitySnapshot state, Vector2 from, Vector2 target, uint now,
            int expansions, int predictions) =>
            routeSearch.TryFindFrom(body, state, from, target, now, out _, expansions, predictions) &&
            routeSearch.LastSearchReachedGoal;

        // 跟路线：每帧只复核下一步现在是否还成立；不成立就把这条边记入失败记忆并放弃整条路线。
        private bool FollowRoute(Player body, CompanionMobilitySnapshot state, Vector2 feet, uint now, ref CompanionMobilityFrame frame)
        {
            var step = route[routeIndex];
            var previous = routeIndex > 0 ? route[routeIndex - 1].Feet : feet;
            float rdx = step.Feet.X - feet.X;
            float rdy = (feet.Y - step.Feet.Y) * body.gravDir;
            if (Math.Abs(rdx) <= 10f && Math.Abs(rdy) <= 14f)
            {
                routeIndex++;
                routeProgressAt = now;
                if (routeIndex >= route.Count) route = null;
                return true;
            }
            if (!StepStillValid(body, state, step, out int move) || now - routeProgressAt > RouteAbandonFrames ||
                !CanEscapeFrom(body, state, step.Feet, feet, lastGoal, now, step.Move == CompanionRouteMove.Walk))
            {
                routeSearch.Block(previous, step.Feet, now);
                return false;
            }
            // 路线接管同样要按刹车距离预判：只松键时身体会带着速度滑进只进不出的地方。
            float brake = BrakeDistance(body, state);
            if (move != 0 &&
                !CompanionNativeContact.Supported(body, body.position + new Vector2(move * brake, 0f), true) &&
                (!CompanionTerrain.TryEdgeLanding(body, move, brake, out var probeFeet) ||
                 !CanEscapeFrom(body, state, probeFeet, feet, lastGoal, now, false)))
            {
                frame.Move = -move;
                return true;
            }
            frame.Move = move;
            if (step.Move == CompanionRouteMove.PlatformDrop && rdy < -8f) frame.Drop = true;
            return true;
        }

        private static bool StepStillValid(Player body, CompanionMobilitySnapshot state, CompanionRouteStep step, out int move)
        {
            move = 0;
            float rdx = step.Feet.X - CompanionNativeContact.Feet(body).X;
            int direction = Math.Abs(rdx) > 2f ? Math.Sign(rdx) : 0;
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
        private void TrackStall(Vector2 feet, int pushingDirection, bool pushing, uint now)
        {
            if (!pushing || !supported)
            {
                stuckChecks = 0;
                lastStallFeet = feet;
                lastStallCheck = now;
                return;
            }
            if (now - lastStallCheck < StallWindow) return;
            lastStallCheck = now;
            stuckChecks = Vector2.DistanceSquared(feet, lastStallFeet) < StallMoved * StallMoved ? stuckChecks + 1 : 0;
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
