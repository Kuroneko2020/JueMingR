using System;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 跟随用本能层：能走就走、遇坎本地试跳、卡住先退两步再换向。
    // 这里不做路线证明，也没有任何"无路就站着"的出口；长距离绕行由后续实现接入。
    // 离开地面前是否致命由智能防摔判定，有空中自救手段时直接放行。
    internal sealed class CompanionNavigator
    {
        private const int StallWindow = 10;
        private const int StallChecksBeforeUnstick = 2;
        private const int UnstickFrames = 24;
        private const int UnstickBackFrames = 10;
        private const int RescueCooldown = 12;
        private const int JumpInterval = 20;
        private const float StallMoved = 2f;
        private const float HeadRoom = 16f;
        private const float JumpRiseSpeed = 3f;
        private const float GoalRiseSpeed = 3f;
        private const int ConfirmAirborneFrames = 4;
        private const int IgnoreAirborneFrames = 90;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
        private bool supported, hasGoal, jumpHolding;
        private Vector2 lastGoal, lastStallFeet;
        private int stuckChecks, sequence;
        private uint lastStallCheck, unstickUntil, lastRescue, lastJumpFrame;
        private int ownerAirFrames;
        private bool chasingHeight, hasLastGoalY, jumpHeldLastFrame;
        private float lastGoalY;
        private int unstickDirection;

        internal bool PylonConfirmed => false;
        internal int PylonCandidates => 0;
        internal bool ActionCommitted => false;
        internal NavigationQueryStatus QueryStatus => NavigationQueryStatus.Idle;
        internal bool Supported => supported;
        internal bool TemporaryControl => false;
        internal Point? AwaitingCell => null;
        internal Point? AwaitingRouteCell => null;
        internal bool HasBoundedFollowWait => false;

        internal bool TemporaryStandpointFailed(Vector2 feet) => false;
        internal CompanionNavigationProgress ReadTaskProgress(Vector2 feetGoal) => default;
        internal Vector2 DeliveredTravelAxis(CompanionMovementDelivery delivery, Vector2 feet) => Vector2.Zero;
        internal bool NeedsPlanning(Player body, CompanionMobilityState native) => false;
        internal bool HasTaskPylonReceipt(Guid job, Point? source, Point? destination) => false;
        internal bool HasTaskPylonPending(Guid job, CompanionMobilityState native) => false;
        internal void CarryPylonReceipt(Guid previousJob, Guid nextJob) { }
        internal bool ObserveOwnerTrail(CompanionOwnerTrail trail, CompanionMobilityState native) => false;
        internal void OfferTemporaryControl(Vector2? feet, float spacing) { }
        internal void RecordDelivery(CompanionMovementDelivery delivery) { }
        internal void Observe(Player body, CompanionMobilityState native) => supported = CompanionNativeContact.ObservedSupport(body);

        internal void ResetPosition()
        {
            stuckChecks = 0;
            unstickUntil = 0;
        }

        internal void IntentChanged(CompanionMobilityState native) => stuckChecks = 0;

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
            if (body.CCed || state.Controlled || !body.active || body.dead)
            {
                frame.Status = "停留";
                jumpHeldLastFrame = frame.Jump;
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
            bool traceBlocked = false, traceStrideDescends = false, traceHeadRoom = false, traceLeaving = false, traceCanLeave = true;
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

            // 钩爪救生之后一旦站稳就松钩，否则会一直挂在上面。
            if (state.GrappleAttached && supported)
            {
                frame.Activation = CompanionMovementActivation.ReleaseHook;
                frame.Sequence = ++sequence;
                Trace(now, dx, dy, ownerInAir, targetVelocity.Y, supported, false, false, false, false, true, frame, false, true);
                jumpHeldLastFrame = frame.Jump;
                return frame;
            }

            if (now < unstickUntil)
            {
                // 先退两步再换向走。脱困期间不按跳，否则有翅膀时会直接起飞。
                bool backing = unstickUntil - now > UnstickFrames - UnstickBackFrames;
                frame.Move = backing ? unstickDirection : -unstickDirection;
                jumpHolding = false;
                Trace(now, dx, dy, ownerInAir, targetVelocity.Y, supported, false, false, false, false, true, frame, true, state.GrappleAttached);
                jumpHeldLastFrame = frame.Jump;
                return frame;
            }

            if (!emergency && Math.Abs(dx) <= desired.Horizontal && Math.Abs(dy) <= desired.Vertical &&
                (!desired.RequiresStableSupport || supported))
            {
                frame.Status = "停留";
                stuckChecks = 0;
                lastStallFeet = feet;
                jumpHolding = false;
                Trace(now, dx, dy, ownerInAir, targetVelocity.Y, supported, false, false, false, false, true, frame, false, state.GrappleAttached);
                jumpHeldLastFrame = frame.Jump;
                return frame;
            }

            if (emergency)
            {
                frame.Move = threatDirection != 0 ? threatDirection : direction;
                frame.Jump = supported && JumpAllowed(now);
                frame.Vertical = state.Wet ? -1 : 0;
            }
            else if (state.Wet && !state.Shimmer)
            {
                frame.Move = direction;
                frame.Vertical = dy > 8f ? -1 : dy < -8f ? 1 : 0;
            }
            else if (!supported)
            {
                frame.Move = direction;
                // 没有持续飞行能力时，起跳后上升期间按住跳才跳得高；有翅膀等持续飞行能力时
                // 按住跳会一直飞，所以只在目标仍在上方时按住。
                bool rising = body.velocity.Y * body.gravDir < 0f;
                if (!rising) jumpHolding = false;
                frame.Jump = jumpHolding && rising && !CanFly(state) || dy > 8f && CanRise(state);
                if (body.velocity.Y * body.gravDir > 0f && now - lastRescue >= RescueCooldown && FallingIsFatal(body))
                    TryRescue(body, state, ref frame);
            }
            else
            {
                frame.Move = direction;
                Vector2 leavingFrom = body.position;
                bool leaving = false, blocked = false, strideDescends = false;
                if (direction != 0 && CompanionTerrain.TryStride(body, direction, out var step))
                {
                    if (step.Wall) { blocked = true; leaving = true; }
                    else if (!step.Ground) { leaving = true; leavingFrom = step.Position; }
                    else strideDescends = (step.Position.Y - body.position.Y) * body.gravDir > .5f;
                }
                bool headRoom = CompanionTerrain.HasHeadRoom(body, HeadRoom);
                // 目标在上方但飞行时间已耗尽时不跳：落地并松开跳才会回满飞行时间。
                bool wantJump = headRoom && (blocked ? JumpAllowed(now) : dy > 16f && !FlightSpent(state));
                // 原版起跳要求按下沿：连续按住不会起跳，所以按住一帧后必须先松一帧。
                if (wantJump)
                {
                    frame.Jump = !jumpHeldLastFrame;
                    if (!blocked) leaving = true;
                }
                // 目标在下方：顺地走能下降就只走；否则脚下是可穿平台才按"下"；
                // 都不是就走出边缘，由下面的防摔判定决定能不能走。
                else if (dy < -16f && !strideDescends)
                {
                    leaving = true;
                    if (CompanionTerrain.TryDropThrough(body, out _)) frame.Drop = true;
                }
                if (leaving && !CanLeaveGround(body, state, leavingFrom))
                {
                    frame.Move = 0;
                    frame.Jump = false;
                    frame.Drop = false;
                    traceCanLeave = false;
                }
                traceBlocked = blocked;
                traceStrideDescends = strideDescends;
                traceHeadRoom = headRoom;
                traceLeaving = leaving;
            }

            if (frame.Jump && supported)
            {
                lastJumpFrame = now;
                jumpHolding = true;
            }
            else if (supported) jumpHolding = false;
            TrackStall(feet, frame.Move != 0 ? frame.Move : direction, frame.Move != 0, now);
            jumpHeldLastFrame = frame.Jump;
            Trace(now, dx, dy, ownerInAir, targetVelocity.Y, supported, traceBlocked, traceStrideDescends,
                traceHeadRoom, traceLeaving, traceCanLeave, frame, false, state.GrappleAttached);
            return frame;
        }

        // 一次性诊断（Issue #203）：每 16 帧记一行，定位后删除。
        private void Trace(uint now, float dx, float dy, bool ownerInAir, float ownerVy, bool supported,
            bool blocked, bool strideDescends, bool headRoom, bool leaving, bool canLeave,
            CompanionMobilityFrame frame, bool unstick, bool hooked)
        {
            if ((now & 15) != 0) return;
            CompanionNavTrace.Record(string.Format(
                "{0} {1:F1} {2:F1} {3} {4} {5} {6:F2} {7} {8} {9} {10} {11} {12} {13} {14} {15} {16} {17}",
                now, dx, dy, chasingHeight ? 1 : 0, ownerAirFrames, ownerInAir ? 1 : 0, ownerVy, supported ? 1 : 0,
                blocked ? 1 : 0, strideDescends ? 1 : 0, headRoom ? 1 : 0, leaving ? 1 : 0, canLeave ? 1 : 0,
                frame.Move, frame.Jump ? 1 : 0, frame.Drop ? 1 : 0, unstick ? 1 : 0, hooked ? 1 : 0));
        }

        private bool JumpAllowed(uint now) => now - lastJumpFrame >= JumpInterval;

        // 离开地面之前：有空中自救手段就直接放行，否则必须判定落点摔不死。
        private static bool CanLeaveGround(Player body, CompanionMobilitySnapshot state, Vector2 from)
        {
            if (HasAerialRescue(body, state)) return true;
            long reads = 0;
            var contact = SmartFallGeometry.Contact(from, Vector2.Zero, body.width, body.height, body.gravity,
                body.maxFallSpeed, body.gravDir, false, ref reads);
            if (!contact.Found) return false;
            float impact = Math.Min(body.maxFallSpeed, Math.Abs(body.gravity) * contact.Ticks);
            return !SmartFallCapabilities.ProspectiveRisk(body, contact, from.Y, impact);
        }

        // 只认"从当前高度落到预测落点"是否致命，不用身体的实时下落起点，避免误判成一直在坠落。
        private static bool FallingIsFatal(Player body)
        {
            long reads = 0;
            var contact = SmartFallGeometry.Contact(body, ref reads);
            if (!contact.Found) return false;
            float impact = Math.Min(body.maxFallSpeed, body.velocity.Y * body.gravDir + Math.Abs(body.gravity) * contact.Ticks);
            return SmartFallCapabilities.ProspectiveRisk(body, contact, body.position.Y, impact);
        }

        private static bool HasAerialRescue(Player body, CompanionMobilitySnapshot state)
        {
            if (CanRise(state)) return true;
            var hook = body.QuickGrapple_GetItemToUse();
            return hook != null && !hook.IsAir && state.HookRange > 0f;
        }

        private static bool CanFly(CompanionMobilitySnapshot state) =>
            state.UnlimitedWings || state.Wings > 0 && state.WingTime > 0f || state.RocketAvailable ||
            state.MountFly || state.MountHover;

        private static bool CanRise(CompanionMobilitySnapshot state) => CanFly(state) || state.ExtraJumps > 0;

        private static bool HasFlightGear(CompanionMobilitySnapshot state) =>
            state.Wings > 0 || state.RocketBoots > 0 || state.MountFly || state.MountHover || state.UnlimitedWings;

        // 有飞行道具但飞行时间已耗尽：原版要站在地上并松开跳才回满，
        // 这时继续原地连跳会让它永远恢复不了。
        private static bool FlightSpent(CompanionMobilitySnapshot state) =>
            HasFlightGear(state) && !CanFly(state) && state.ExtraJumps <= 0;

        // 已经在致命下落里：优先钩爪，否则用翅膀/火箭靴/二段跳自救。
        private void TryRescue(Player body, CompanionMobilitySnapshot state, ref CompanionMobilityFrame frame)
        {
            lastRescue = Main.GameUpdateCount;
            var hook = body.QuickGrapple_GetItemToUse();
            if (hook != null && !hook.IsAir && state.HookRange > 0f && !state.GrappleAttached)
            {
                long reads = 0;
                var contact = SmartFallGeometry.Contact(body, ref reads);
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
            if (CanRise(state)) frame.Jump = true;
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
            unstickDirection = pushingDirection != 0 ? -pushingDirection : 1;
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
            Status = null
        };
    }
}
