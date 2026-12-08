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
        private const float SettledSpeed = .5f;
        private const int IgnoreAirborneFrames = 90;
        private const int ChaseExitFrames = 30;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
        private bool supported, hasGoal, jumpHolding;
        private Vector2 lastGoal, lastStallFeet;
        private int stuckChecks, sequence;
        private uint lastStallCheck, unstickUntil, lastRescue, lastJumpFrame, ownerAirborneSince;
        private bool chasingHeight;
        private int chaseMisses;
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
            // 主人空中时的高度差是否当真：离地不足一段时间、还在上升、或自己够不着，都不当真。
            // 主人落地后一律按真实高度差行动。
            if (!ownerInAir)
            {
                ownerAirborneSince = 0;
                chasingHeight = true;
                chaseMisses = 0;
            }
            else
            {
                if (ownerAirborneSince == 0)
                {
                    ownerAirborneSince = now;
                    chasingHeight = false;
                    chaseMisses = 0;
                }
                bool settled = now - ownerAirborneSince >= IgnoreAirborneFrames &&
                    targetVelocity.Y * body.gravDir >= -SettledSpeed && CanReach(state, dy);
                if (settled) { chasingHeight = true; chaseMisses = 0; }
                else if (chasingHeight && ++chaseMisses >= ChaseExitFrames) chasingHeight = false;
            }
            if (!chasingHeight && dy > 0f) dy = 0f;

            if (now < unstickUntil)
            {
                // 先退两步再换向走。脱困期间不按跳，否则有翅膀时会直接起飞。
                bool backing = unstickUntil - now > UnstickFrames - UnstickBackFrames;
                frame.Move = backing ? unstickDirection : -unstickDirection;
                jumpHolding = false;
                return frame;
            }

            if (!emergency && Math.Abs(dx) <= desired.Horizontal && Math.Abs(dy) <= desired.Vertical &&
                (!desired.RequiresStableSupport || supported))
            {
                frame.Status = "停留";
                stuckChecks = 0;
                lastStallFeet = feet;
                jumpHolding = false;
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
                // 起跳后上升期间继续按住跳才跳得高；目标在上方且有上升手段时也按住。
                bool rising = body.velocity.Y * body.gravDir < 0f;
                if (!rising) jumpHolding = false;
                frame.Jump = jumpHolding && rising || dy > 8f && CanRise(state);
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
                if (blocked) frame.Jump = headRoom && JumpAllowed(now);
                // 目标在上方时落地即可再跳，和真人按住空格一样；只有贴墙试跳才留间隔。
                else if (dy > 16f) { frame.Jump = headRoom; leaving = true; }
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
                }
            }

            if (frame.Jump && supported)
            {
                lastJumpFrame = now;
                jumpHolding = true;
            }
            else if (supported) jumpHolding = false;
            TrackStall(feet, frame.Move != 0 ? frame.Move : direction, frame.Move != 0, now);
            return frame;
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

        private static bool CanRise(CompanionMobilitySnapshot state) =>
            state.Wings > 0 || state.RocketAvailable || state.MountFly || state.MountHover ||
            state.UnlimitedWings || state.ExtraJumps > 0;

        // 一次普通起跳能升多高：按原版起跳速度与重力逐帧累加到速度归零。
        private static float JumpApex(CompanionMobilitySnapshot state)
        {
            float height = 0f, speed = state.JumpSpeed;
            for (int tick = 0; tick < 60 && speed > 0f; tick++)
            {
                height += speed;
                speed -= Math.Abs(state.Gravity);
            }
            return height;
        }

        // 主人高出这么多时自己够不够得着：普通跳（有二段跳算两段）以内算够得着，
        // 有持续飞行能力也算；否则不追高度，只走水平。
        private static bool CanReach(CompanionMobilitySnapshot state, float rise)
        {
            if (rise <= 0f) return true;
            float apex = JumpApex(state);
            if (state.ExtraJumps > 0) apex *= 2f;
            return rise <= apex || state.Wings > 0 || state.RocketAvailable || state.MountFly ||
                state.MountHover || state.UnlimitedWings;
        }

        // 已经在致命下落里：优先钩爪，否则用翅膀/火箭靴/二段跳自救。
        private void TryRescue(Player body, CompanionMobilitySnapshot state, ref CompanionMobilityFrame frame)
        {
            lastRescue = Main.GameUpdateCount;
            var hook = body.QuickGrapple_GetItemToUse();
            if (hook != null && !hook.IsAir && state.HookRange > 0f)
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
