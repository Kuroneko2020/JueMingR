using System;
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
        private const float StallMoved = 2f;
        private const float HeadRoom = 16f;
        private const float JumpRiseSpeed = 3f;
        private const float GoalRiseSpeed = 3f;
        private const int ConfirmAirborneFrames = 4;
        private const int IgnoreAirborneFrames = 90;
        private const float TaskArrivedHorizontal = 8f, TaskArrivedVertical = 16f;
        private const float FollowBandHorizontal = 96f, FollowBandVertical = 64f;

        private readonly SmartFallGrapple rescueHook = new SmartFallGrapple();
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
                if (supported && JumpAllowed(now) && CanJump(body, state, frame.Move))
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
                        if (!retreat.Ground && !CanWalkOff(body, state, retreat.Position)) move = 0;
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

            bool safetyBlocked = false;
            if (state.Wet && !state.Shimmer)
            {
                frame.Move = direction;
                frame.Vertical = dy > 8f ? -1 : dy < -8f ? 1 : 0;
            }
            else if (!supported)
            {
                frame.Move = direction;
                bool rising = body.velocity.Y * body.gravDir < 0f;
                if (!rising) jumpHolding = false;
                // 上升期间按住跳才跳得高；钩爪挂着时不按，避免拔钩。
                // 需要新的起跳（二段跳）时必须先松一帧，连续按住不会触发。
                bool holdHeight = jumpHolding && rising && !CanFly(state);
                bool wantRise = dy > 8f && CanRise(state) && !state.GrappleAttached;
                if (holdHeight) frame.Jump = true;
                else if (wantRise) frame.Jump = CanFly(state) || !jumpHeldLastFrame;
                if (body.velocity.Y * body.gravDir > 0f && now - lastRescue >= RescueCooldown && FallingIsFatal(body))
                    TryRescue(body, state, ref frame);
            }
            else
            {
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
                bool wantJump = headRoom && (blocked ? JumpAllowed(now) : dy > 16f && !FlightSpent(state));
                if (wantJump)
                {
                    // 原版起跳要求按下沿：连续按住不会起跳，所以按住一帧后必须先松一帧。
                    frame.Jump = !jumpHeldLastFrame;
                    if (!CanJump(body, state, direction)) { frame.Jump = false; safetyBlocked = true; }
                }
                // 目标在下方：顺地走能下降就只走；否则脚下是可穿平台才按"下"；
                // 都不是就走出边缘。两者都要先过防摔判定。
                else if (dy < -16f && !strideDescends)
                {
                    if (CompanionTerrain.TryDropThrough(body, out _) && CanDropThrough(body, state)) frame.Drop = true;
                    else safetyBlocked = true;
                }
                if (edgeAhead && !CanWalkOff(body, state, edgeFrom))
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
            // 被安全判定挡住也算"想走却没动"，否则会永久站着。
            TrackStall(feet, frame.Move != 0 ? frame.Move : direction, frame.Move != 0 || safetyBlocked, now);
            return frame;
        }

        private bool JumpAllowed(uint now) => now - lastJumpFrame >= JumpInterval;

        // 走出边缘：落点必须摔不死。
        private static bool CanWalkOff(Player body, CompanionMobilitySnapshot state, Vector2 from)
        {
            if (HasAerialRescue(body, state)) return true;
            long reads = 0;
            var contact = SmartFallGeometry.Contact(from, Vector2.Zero, body.width, body.height, body.gravity,
                body.maxFallSpeed, body.gravDir, false, ref reads);
            return LandingIsSafe(body, contact, from.Y);
        }

        // 穿平台：按着"下"扫掠，平台视为可穿过，落点才是真正的下方。
        private static bool CanDropThrough(Player body, CompanionMobilitySnapshot state)
        {
            if (HasAerialRescue(body, state)) return true;
            long reads = 0;
            var contact = SmartFallGeometry.Contact(body.position, Vector2.Zero, body.width, body.height, body.gravity,
                body.maxFallSpeed, body.gravDir, true, ref reads);
            return LandingIsSafe(body, contact, body.position.Y);
        }

        // 起跳：先按原版起跳速度与重力算出最高点，再从最高点带水平速度向下扫。
        // 直接从地面扫整条弧线时，低重力下弧线会超出扫掠视野而被误判成危险。
        private static bool CanJump(Player body, CompanionMobilitySnapshot state, int direction)
        {
            if (HasAerialRescue(body, state)) return true;
            float rise = 0f, speed = state.JumpSpeed, gravity = Math.Abs(body.gravity);
            for (int tick = 0; tick < 120 && speed > 0f; tick++)
            {
                rise += speed;
                speed -= gravity;
            }
            var apex = body.position - new Vector2(0f, rise * body.gravDir);
            long reads = 0;
            var velocity = new Vector2(direction * Math.Max(Math.Abs(body.velocity.X), 3f), 0f);
            var contact = SmartFallGeometry.Contact(apex, velocity, body.width, body.height, body.gravity,
                body.maxFallSpeed, body.gravDir, false, ref reads);
            return LandingIsSafe(body, contact, apex.Y);
        }

        // 扫不到落点说明落差超出 48 tick 视野（远超 25 格致命阈值），按危险处理。
        private static bool LandingIsSafe(Player body, SmartFallContact contact, float fromY)
        {
            if (!contact.Found) return false;
            float impact = Math.Min(body.maxFallSpeed, Math.Abs(body.gravity) * contact.Ticks);
            return !SmartFallCapabilities.ProspectiveRisk(body, contact, fromY, impact);
        }

        // 空中：扫不到落点同样按致命处理，否则最深的坠落反而不自救。
        private static bool FallingIsFatal(Player body)
        {
            long reads = 0;
            var contact = SmartFallGeometry.Contact(body, ref reads);
            if (!contact.Found) return true;
            float impact = Math.Min(body.maxFallSpeed, body.velocity.Y * body.gravDir + Math.Abs(body.gravity) * contact.Ticks);
            return SmartFallCapabilities.ProspectiveRisk(body, contact, body.position.Y, impact);
        }

        // 钩爪必须真的能用：被诅咒、禁用物品或被控制时手里有钩爪也放不出去。
        private static bool HasAerialRescue(Player body, CompanionMobilitySnapshot state)
        {
            if (CanRise(state)) return true;
            if (body.noItems || body.cursed || body.CCed || state.HandBusy) return false;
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
            if (CanRise(state)) frame.Jump = !jumpHeldLastFrame;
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
