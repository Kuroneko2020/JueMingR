using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        private uint? transportBackoff;
        private int transportSequence;
        internal int TransportCells { get; private set; }

        private void ResetTransport()
        {
            transportBackoff = null;
            liftProbe = null;
            ForgetRailExit();
            landingRide = false;
            stalledRide = 0;
            ropeDeparture = ropeStarted = null;
            transportSequence = 0;
            TransportCells = 0;
        }

        // Low breath preempts follow (including TryEnvironment). Up alone
        // cannot start another flipper stroke. Keep the real release frame
        // even on the bottom when another threat also suggests jumping.
        private static bool AirStroke(Player body, CompanionMobilitySnapshot state, ref CompanionMobilityFrame frame)
        {
            if (!body.wet || body.breath >= body.breathMax / 3 || body.gills || state.BreathProtected ||
                !state.Wet || body.gravDir != 1 || state.Lava || state.Shimmer ||
                body.mount.Active || state.Pulley || state.GrappleAttached || state.GrappleInFlight) return false;
            // Ordinary swimmers can push off only from a real floor. Release
            // Jump during descent to make the first legal edge available.
            frame.Jump = body.jump > 0 || state.ReleaseJump && (state.CanSwim || CompanionNativeContact.ObservedSupport(body));
            return true;
        }

        private bool TryEnvironment(Player body, CompanionMobilityState native, Vector2 feetGoal,
            Vector2 targetVelocity, bool ownerInAir, ref CompanionMobilityFrame frame)
        {
            var state = native.Observed;
            if (!body.IsRidingTracks) ForgetRailExit();
            if (body.gravDir != 1f || state.Shimmer || native.AwaitingEquipmentObservation) return false;
            if (native.Result == CompanionMobilityResult.Started && native.Action == CompanionMovementActivation.QuickCart)
                return true;
            if (state.GrappleAttached || state.GrappleInFlight) return false;
            if (transportSequence != 0 && native.Sequence == transportSequence &&
                native.Result == CompanionMobilityResult.Rejected)
            {
                transportBackoff = Main.GameUpdateCount;
                transportSequence = 0;
            }
            Vector2 delta = feetGoal - body.Bottom;
            if (body.mount.Active)
            {
                if (!Ride(body, state, delta, targetVelocity, ownerInAir, ref frame)) return false;
            }
            else if (state.Wet && state.CanSwim && !state.Lava && !state.Pulley && delta.Y < -12)
            {
                // JumpMovement spends a real flipper stroke, then requires
                // releaseJump again. Merman keeps the hold alive until dry.
                // Use the native observation so removing a shell or leaving
                // the water hands control back without a synthetic jump.
                frame.Jump = body.jump > 0 || state.ReleaseJump;
                frame.Move = Math.Abs(delta.X) > 16 ? Math.Sign(delta.X) : 0;
            }
            else
            {
                stalledRide = 0;
                landingRide = false;
                bool wings = CanFly(body, native) && (state.UnlimitedWings || state.WingTime > 0) && !FlightBlocked;
                bool useRope = (state.Pulley || ropeDeparture.HasValue || !wings && !state.Wet) &&
                    UseRope(body, delta, ref frame);
                if (!useRope)
                {
                    if (state.HandBusy || state.DashActive || state.Lava || wings && (Flying || !supported) ||
                        committed && !supported && !walkedOff ||
                        transportBackoff.HasValue && Main.GameUpdateCount - transportBackoff.Value < 60) return false;
                    if (!(state.CanUseCart && !state.Wet && BoardRail(body, delta, ref frame)) &&
                        !SelectMount(body, state, delta, wings, ref frame)) return false;
                }
            }
            StopFlight();
            ClearProgram();
            frame.ActionId = pendingAction = ++actionId;
            if (frame.Activation != CompanionMovementActivation.None)
            {
                frame.Sequence = transportSequence = ++sequence;
                if (frame.Activation == CompanionMovementActivation.Dismount) transportBackoff = Main.GameUpdateCount;
            }
            GuardBoundary(body, ref frame);
            return true;
        }

        private uint? liftProbe;
        private int stalledRide;
        private Vector2 lastRideFeet;
        private bool landingRide;

        // A new shape invalidates the route's dimensions. Keep following
        // the current route until the candidate itself clears both strips,
        // including the turn above the lip. Do not spend every frame checking
        // all the same inventory entries under an unchanged roof.
        private bool MountRoute(Player body, CompanionMountChoice choice, Vector2 delta)
        {
            float rise = Math.Min(-delta.Y + 12, CompanionRouteGrid.MaxHeight * 16f);
            int cross = Math.Min((int)Math.Ceiling(Math.Abs(delta.X)), CompanionRouteGrid.MaxWidth * 16);
            var top = body.Bottom - new Vector2(choice.Width * .5f, choice.Height + rise);
            int shaft = choice.Height + (int)Math.Floor(rise);
            TransportCells += (choice.Width / 16 + 2) * (shaft / 16 + 2);
            if (!CompanionMobilityGeometry.TransportSpace(top, choice.Width, shaft)) return false;
            if (cross <= 8) return true;
            if (delta.X < 0) top.X -= cross;
            TransportCells += ((cross + choice.Width) / 16 + 2) * (choice.Height / 16 + 2);
            return CompanionMobilityGeometry.TransportSpace(top, choice.Width + cross, choice.Height);
        }

        private bool NeedLanding(Player body, Vector2 delta)
        {
            if (!landingRide)
            {
                if (!movementDeliveredAt.HasValue || Main.GameUpdateCount - movementDeliveredAt.Value > 1 ||
                    Vector2.DistanceSquared(lastRideFeet, body.Bottom) > 4f * 4f ||
                    Math.Abs(delta.Y) < 12 && Math.Abs(delta.X) < 48)
                {
                    stalledRide = 0;
                    lastRideFeet = body.Bottom;
                }
                else if (++stalledRide > 18) landingRide = true;
                if (delta.Y < -24 && body.velocity.Y >= -.1f && !Headroom(body)) landingRide = true;
            }
            return landingRide;
        }

        private bool Corridor(Player body, int width, int height, int side, int ahead)
        {
            var top = body.Bottom - new Vector2(width * .5f + (side < 0 ? ahead : 0), height);
            TransportCells += ((width + ahead) / 16 + 2) * (height / 16 + 2);
            return CompanionMobilityGeometry.TransportSpace(top, width + ahead, height);
        }

        private bool SelectMount(Player body, CompanionMobilitySnapshot state, Vector2 delta, bool wings, ref CompanionMobilityFrame frame)
        {
            var choices = state.MountChoices;
            if (choices == null || choices.Length == 0) return false;
            int side = Math.Sign(delta.X);
            float distance = Math.Abs(delta.X);
            bool climb = !wings && delta.Y < -96f;
            bool swim = state.Wet && (Math.Abs(delta.Y) > 32f || distance > 80f || state.Breath < state.BreathMax / 2);
            bool run = supported && !state.Wet && distance > 240f && Math.Abs(delta.Y) < 48f;
            bool tight = supported && distance > 48 && Math.Abs(delta.Y) < 32 && !Corridor(body, body.width, body.height, side, 42);
            if (!climb && !swim && !run && !tight) return false;
            if (climb && !swim)
            {
                if (liftProbe.HasValue && Main.GameUpdateCount - liftProbe.Value < 5) return false;
                liftProbe = Main.GameUpdateCount;
            }

            // Compare only admitted, live sources. Selection never changes an
            // equipment slot. The winning item goes through QuickMount or the
            // same inventory ItemCheck that a normal hand use would consume.
            float best = 0;
            bool ordinaryJump = state.ExtraJumps > 0 || state.RocketAvailable;
            foreach (var choice in choices)
            {
                int type = choice.Type;
                if (!choice.SourceCurrent(body) || type == MountID.Drill || type == MountID.Scutlix ||
                    type == MountID.Santank || type == MountID.Bee && state.Wet ||
                    type == MountID.Bat && (state.Wet || body.dripping)) continue;
                var data = CompanionMobilityState.MountData(type);
                if (data == null) continue;
                int flight = CompanionMobilityState.FlightBudget(body, type, data);
                float score = 0;
                if (tight && choice.Compact && Corridor(body, choice.Width, choice.Height, side, 42))
                    score = 500 - choice.Width - choice.Height;
                else if (swim)
                {
                    if (type == MountID.Turtle) score = state.Breath < state.BreathMax / 2 ? 400 : 120;
                    else if (type == MountID.LavaShark || type == MountID.CuteFishron) score = 130 + choice.WaterSpeed;
                    else if (type == MountID.Flamingo) score = 110;
                    else if (flight > 0 && choice.Hover) score = 90 + choice.RunSpeed;
                }
                else if (climb)
                {
                    if (flight > 0 && (supported || flight == CompanionMountChoice.UnboundedFlight))
                    {
                        // An optimistic ceiling still rejects routes longer
                        // than the native jump plus all remaining lift. The
                        // active ride follows observed time, not this bound.
                        if (flight < CompanionMountChoice.UnboundedFlight &&
                            (data.jumpHeight + flight * 1.5f) * data.jumpSpeed < -delta.Y) continue;
                        score = 200 + Math.Min(100, flight / 10) + choice.RunSpeed - (choice.Compact ? 12 : 0);
                        if (score <= best || !MountRoute(body, choice, delta)) continue;
                    }
                    else if (supported && !ordinaryJump && !HasLiftAlternative && !WaterMount(type) &&
                        type != MountID.PogoStick && !choice.Hover)
                    {
                        // This dry take-off bound only admits a candidate.
                        // The real mounted jump, including its coast after
                        // release, still goes through the ground selector.
                        var jump = state;
                        jump.JumpHeight = data.jumpHeight + (data.MovementStatsAreAdditive ? state.JumpHeight : 0);
                        jump.JumpSpeed = data.jumpSpeed + (data.MovementStatsAreAdditive ? state.JumpSpeed : 0);
                        float rise = CompanionRouteGrid.JumpRise(jump);
                        if (rise >= -delta.Y && rise > CompanionRouteGrid.JumpRise(state) &&
                            MountRoute(body, choice, delta)) score = 100 + jump.JumpSpeed;
                    }
                }
                else if (run && !choice.Compact && !WaterMount(type))
                {
                    // Native sets maxRunSpeed and accRunSpeed separately.
                    // A unicorn and a slime share base speed but have very
                    // different running caps. Skates add to the wearer.
                    float speed = Math.Max(choice.RunSpeed, data.dashSpeed);
                    if (data.MovementStatsAreAdditive) speed += state.Speed;
                    if (speed > Math.Max(state.Speed, body.maxRunSpeed) + .5f && type != MountID.PogoStick &&
                        Corridor(body, choice.Width, choice.Height, side, 48))
                        score = speed + choice.Acceleration * 2;
                }
                if (score <= best || !CompanionMobilityGeometry.MountFits(body, type)) continue;
                using (CompanionCollisionScope.Save()) if (!body.mount.CanMount(type, body)) continue;
                best = score;
                frame.Activation = CompanionMovementActivation.QuickMount;
                frame.MountTypePlusOne = type + 1;
                frame.ItemSlot = choice.ItemSlot;
            }
            return best > 0;
        }

        private static bool WaterMount(int type) => type == MountID.LavaShark || type == MountID.Flamingo || type == MountID.Turtle;

        private bool Ride(Player body, CompanionMobilitySnapshot state, Vector2 delta, Vector2 targetVelocity,
            bool ownerInAir, ref CompanionMobilityFrame frame)
        {
            int type = body.mount.Type;
            if (state.MountCart || body.IsRidingTracks) return RideRail(body, state, delta, ref frame);
            bool near = Math.Abs(delta.X) < 58 && Math.Abs(delta.Y) < 28 && !ownerInAir;
            bool waterOnly = WaterMount(type);
            bool ground = supported || Math.Abs(body.velocity.Y) <= .01f && CompanionNativeContact.Supported(body, body.position);
            bool landing = !state.Wet && (state.MountFly || state.MountHover) && NeedLanding(body, delta);
            if (ground && state.CanDismount && !state.Wet && (near || waterOnly || landing || !state.MountFly && !state.MountHover &&
                !MountID.Sets.DontHoldItems[type] && NoProgressFrames >= RetreatAfter))
            {
                frame.Activation = CompanionMovementActivation.Dismount;
                return true;
            }
            if (landing && !ground)
            {
                if (state.MountHover && (delta.Y <= 0 || CompanionNativeContact.DropDown(body, false, 0,
                    delta.Y, Math.Max(0f, body.velocity.Y)))) frame.Vertical = 1;
                return true;
            }
            if (!state.MountHover && !state.MountFly && !(state.Wet && waterOnly)) return false;

            // Climb before advancing into a higher ledge. A dry shark is
            // grounded and the book's Up input cannot produce ascent.
            float dx = delta.X + targetVelocity.X * 3;
            int side = Math.Sign(dx);
            float brake = body.velocity.X * Math.Abs(body.velocity.X) / (2 * Math.Max(.1f, body.runSlowdown));
            if (Math.Abs(dx) > 24 && side * (dx - brake) > 8) frame.Move = side;
            if (delta.Y < -16 && !state.Wet) frame.Move = 0;
            if (frame.Move != 0 && !Corridor(body, body.width, body.height, side, 32)) frame.Move = 0;
            if (state.MountHover && type != MountID.DarkMageBook)
            {
                // Unlike a landing on a tile, an airborne rendezvous has no
                // collision to stop vertical inertia. Release the held axis
                // before an unlimited hover mount would coast past its owner.
                bool coast = !ground && ownerInAir && state.UnlimitedMountHover && Math.Abs(dx) < 48f &&
                    body.velocity.Y * delta.Y > 0 && Math.Abs(CompanionStepSelector.RestDrift(
                        body.velocity.Y - targetVelocity.Y, body.mount.Acceleration)) >= Math.Abs(delta.Y);
                if (coast) return true;
                if (delta.Y < -8 || delta.Y < 8 && Math.Abs(dx) > 24) frame.Vertical = -1;
                else if ((delta.Y > 24 || near && !ground) && CompanionNativeContact.DropDown(body, false, 0,
                    delta.Y, Math.Max(0f, body.velocity.Y))) frame.Vertical = 1;
                if (ground && frame.Vertical < 0 && !body.releaseUp) frame.Jump = state.ReleaseJump;
            }
            else if (state.Wet && waterOnly)
            {
                frame.Jump = delta.Y < -8 && (body.jump > 0 || state.ReleaseJump);
                frame.Vertical = Math.Abs(delta.Y) > 8 ? Math.Sign(delta.Y) : 0;
            }
            else
            {
                if (ground && delta.Y >= -40) return false;
                frame.Jump = delta.Y < -8 && (body.jump > 0 || ground && state.ReleaseJump ||
                    state.MountFly && state.MountFlightTime > 0);
                if (delta.Y > 12) frame.Vertical = 1;
            }
            return true;
        }
    }
}
