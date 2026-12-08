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
        private const int ProgressCheckFrames = 20;
        private const int StallChecksBeforeUnstick = 2;
        private const int UnstickFrames = 24;
        private const int UnstickBackFrames = 10;
        private const int RescueCooldown = 12;
        private const float ProgressMargin = 6f;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
        private bool supported, hasGoal, hasAnchor;
        private Vector2 lastGoal, progressAnchor;
        private float anchorDistance;
        private int stallChecks, sequence;
        private uint lastProgressCheck, unstickUntil, lastRescue;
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
            hasAnchor = false;
            stallChecks = 0;
            unstickUntil = 0;
        }

        internal void IntentChanged(CompanionMobilityState native)
        {
            hasAnchor = false;
            stallChecks = 0;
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
            if (body.CCed || state.Controlled || !body.active || body.dead)
            {
                frame.Status = "停留";
                return frame;
            }

            var feet = CompanionNativeContact.Feet(body);
            lastGoal = feetGoal;
            hasGoal = true;
            float dx = feetGoal.X - feet.X;
            float dy = (feetGoal.Y - feet.Y) * body.gravDir;
            int direction = Math.Abs(dx) > 2f ? Math.Sign(dx) : 0;
            uint now = Main.GameUpdateCount;

            if (now < unstickUntil)
            {
                // 先退两步，再换向走，必要时带一次跳；不询问任何路线。
                bool backing = unstickUntil - now > UnstickFrames - UnstickBackFrames;
                frame.Move = backing ? unstickDirection : -unstickDirection;
                frame.Jump = !backing && supported;
                return frame;
            }

            if (!emergency && Math.Abs(dx) <= desired.Horizontal && Math.Abs(dy) <= desired.Vertical &&
                (!desired.RequiresStableSupport || supported))
            {
                frame.Status = "停留";
                hasAnchor = false;
                stallChecks = 0;
                lastProgressCheck = now;
                return frame;
            }

            if (emergency)
            {
                frame.Move = threatDirection != 0 ? threatDirection : direction;
                frame.Jump = supported || CanRise(state);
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
                frame.Jump = dy > 8f && CanRise(state);
                if (now - lastRescue >= RescueCooldown && SmartFallCapabilities.Risk(body)) TryRescue(body, state, ref frame);
            }
            else
            {
                frame.Move = direction;
                Vector2 leavingFrom = body.position;
                bool leaving = false;
                if (direction != 0 && TryStepAhead(body, direction, out var step))
                {
                    if (step.Wall) { frame.Jump = true; leaving = true; }
                    else if (!step.Ground) { leaving = true; leavingFrom = step.Position; }
                }
                if (dy > 16f) { frame.Jump = true; leaving = true; }
                else if (dy < -16f) { frame.Drop = true; leaving = true; }
                if (leaving && !CanLeaveGround(body, state, leavingFrom))
                {
                    frame.Move = 0;
                    frame.Jump = false;
                    frame.Drop = false;
                }
            }

            TrackProgress(body, feet, Math.Abs(dx) + Math.Abs(dy), direction, now);
            return frame;
        }

        // 前方一小步用原版接触模拟：不撞墙就走，撞墙才改跳。未知地形不预设受阻。
        private static bool TryStepAhead(Player body, int direction, out CompanionNativeContact.Step step)
        {
            float stride = Math.Max(7f, Math.Abs(body.velocity.X) + 2f);
            var contact = CompanionNativeContact.PlatformContact.Native(body, false, body.stairFall);
            var move = new Vector2(direction * stride, Math.Max(.05f, body.gravity) * body.gravDir);
            return CompanionNativeContact.TryMove(body, body.position, move, contact, true, out step);
        }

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

        private static bool HasAerialRescue(Player body, CompanionMobilitySnapshot state)
        {
            if (CanRise(state)) return true;
            var hook = body.QuickGrapple_GetItemToUse();
            return hook != null && !hook.IsAir && state.HookRange > 0f;
        }

        private static bool CanRise(CompanionMobilitySnapshot state) =>
            state.Wings > 0 || state.RocketAvailable || state.MountFly || state.MountHover ||
            state.UnlimitedWings || state.ExtraJumps > 0;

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

        private void TrackProgress(Player body, Vector2 feet, float distance, int direction, uint now)
        {
            if (now - lastProgressCheck < ProgressCheckFrames) return;
            lastProgressCheck = now;
            if (!hasAnchor || distance < anchorDistance - ProgressMargin)
            {
                hasAnchor = true;
                progressAnchor = feet;
                anchorDistance = distance;
                stallChecks = 0;
                return;
            }
            if (++stallChecks < StallChecksBeforeUnstick) return;
            stallChecks = 0;
            hasAnchor = false;
            unstickUntil = now + UnstickFrames;
            unstickDirection = direction != 0 ? -direction : body.direction != 0 ? -body.direction : 1;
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
