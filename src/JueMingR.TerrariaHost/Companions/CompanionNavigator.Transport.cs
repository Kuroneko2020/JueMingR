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
            ridge = default;
            failedRidge = null;
            refusedRide = null;
            liftDeck = null;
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
                if (!RideShaft(body, state, feetGoal, ref frame) &&
                    !TryFishingDeck(body, state, feetGoal, ref frame) &&
                    !Ride(body, state, delta, targetVelocity, ownerInAir, ref frame)) return false;
                if (frame.Vertical > 0 && state.UnlimitedMountHover && !state.Wet &&
                    !HoverDescentClear(body, frame.Move)) frame.Vertical = 0;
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
                liftDeck = null;
                bool wings = CanFly(body, native) && (state.UnlimitedWings || state.WingTime > 0) && !FlightBlocked;
                bool useRope = (state.Pulley || ropeDeparture.HasValue || !wings && !state.Wet) &&
                    UseRope(body, delta, ref frame);
                if (!useRope)
                {
                    if (state.HandBusy || state.DashActive || state.Lava || wings && (Flying || !supported) ||
                        committed && !supported && !walkedOff ||
                        transportBackoff.HasValue && Main.GameUpdateCount - transportBackoff.Value < 60) return false;
                    if (!(supported && !wings && !state.Wet && BoardShaft(body, state, feetGoal, ref frame)) &&
                        !(state.CanUseCart && !state.Wet && BoardRail(body, delta, ref frame)) &&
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
        private Vector2? liftDeck;
        private Vector2 liftGoal;
        private uint liftStarted;
        private int liftMount;

        // Use only the routed vertical leg. A two-tile shaft leaves less
        // than one tick of cruising speed on either side. Settle at its
        // mouth before asking the real mount to change the body shape.
        private bool BoardShaft(Player body, CompanionMobilitySnapshot state, Vector2 goal, ref CompanionMobilityFrame frame)
        {
            if (route == null || state.MountChoices == null || state.MountChoices.Length == 0 ||
                Vector2.DistanceSquared(route.RequestGoal, goal) > RouteGoalShift * RouteGoalShift ||
                !route.TryPlatformRise(body.Bottom, out var deck)) return false;
            bool hover = false;
            foreach (var choice in state.MountChoices)
                if (choice.Hover && choice.FlightTicks == CompanionMountChoice.UnboundedFlight &&
                    choice.Type != MountID.Drill && choice.SourceCurrent(body)) { hover = true; break; }
            if (!hover) return false;
            // Adjacent rises share a shaft. Only combine directly
            // consecutive edges, then verify that entire column below.
            for (int i = route.Cursor; i < route.Moves.Length && i <= route.Cursor + 2; i++)
            {
                if (route.Moves[i] != CompanionRouteMove.PlatformRise || route.Points[i + 1] != deck) continue;
                deck.X = route.Points[i].X;
                if (i + 1 < route.Moves.Length && route.Moves[i + 1] == CompanionRouteMove.PlatformRise &&
                    Math.Abs(route.Points[i + 1].X - deck.X) <= 3f)
                    deck.Y = route.Points[i + 2].Y;
                break;
            }
            float gap = deck.X - body.Center.X;
            float drift = CompanionStepSelector.RestDrift(body.velocity.X, body.runSlowdown);
            if (Math.Abs(gap) > 3 || Math.Abs(body.velocity.X) > .01f)
            {
                if (!DirectApproach(body, gap) ||
                    !ExitStrip(body, body.position, body.position + new Vector2(gap, 0), true)) return false;
                if (Math.Abs(gap - drift) > 3) frame.Move = Math.Sign(gap - drift);
                return true;
            }
            var top = new Vector2(body.position.X, deck.Y - body.height);
            var turn = new Ridge { X = body.Center.X, Y = deck.Y, End = body.Center.X };
            if (CompanionRouteGrid.Classify((int)(body.Center.X / 16f), (int)Math.Round(deck.Y / 16f)) != CompanionRouteGrid.Platform ||
                !ExitStrip(body, top, body.position, false) || !SelectMount(body, state, goal - body.Bottom, false, ref frame, turn))
                return false;
            liftDeck = deck;
            liftGoal = goal;
            liftStarted = Main.GameUpdateCount;
            liftMount = frame.MountTypePlusOne - 1;
            return true;
        }

        // Keep the platform as the receiving floor across the QuickMount
        // receipt. Following the owner directly here would pull us into
        // the shaft wall, or press Down through the deck under a low roof.
        private bool RideShaft(Player body, CompanionMobilitySnapshot state, Vector2 goal, ref CompanionMobilityFrame frame)
        {
            if (!liftDeck.HasValue) return false;
            var deck = liftDeck.Value;
            if (Main.GameUpdateCount - liftStarted > 2 * RouteAbandonFrames || body.mount.Type != liftMount ||
                !state.UnlimitedMountHover || state.Wet ||
                Vector2.DistanceSquared(liftGoal, goal) > RouteGoalShift * RouteGoalShift ||
                CompanionRouteGrid.Classify((int)(body.Center.X / 16f), (int)Math.Round(deck.Y / 16f)) != CompanionRouteGrid.Platform)
            {
                liftDeck = null;
                return false;
            }
            float height = deck.Y - body.Bottom.Y;
            if (height < 0)
            {
                var top = body.position - new Vector2(0, Math.Min(16f, -height));
                if (!ExitStrip(body, top, body.position, false)) { liftDeck = null; return false; }
                float up = Math.Max(0f, -body.velocity.Y);
                if (up + CompanionStepSelector.RestDrift(up, body.mount.Acceleration) < 1f - height)
                {
                    frame.Vertical = -1;
                    frame.Jump = supported && !body.releaseUp && state.ReleaseJump;
                }
            }
            // Hover mounts that always ignore platforms cannot report
            // standing on one. Prove support for the dismounted shape,
            // with Down released and a resting body over this exact deck.
            else if (height <= 2 && CanLandOnDeck(body, state))
            {
                liftDeck = null;
                frame.Activation = CompanionMovementActivation.Dismount;
            }
            else if (height > 1 && body.velocity.Y >= -.01f && HoverDown(body, height - 1)) frame.Vertical = 1;
            return true;
        }

        private static bool CanLandOnDeck(Player body, CompanionMobilitySnapshot state) =>
            !body.controlDown && Math.Abs(body.velocity.Y) < .01f && state.CanDismount &&
            CompanionNativeContact.TryMoveShape(body, (int)body.DefaultSize.X, (int)body.DefaultSize.Y,
                body.Bottom - new Vector2(body.DefaultSize.X * .5f, body.DefaultSize.Y), new Vector2(0, 2),
                CompanionNativeContact.PlatformContact.Geometry(true), false, out var floor) && floor.Ground;

        // Mount.Hover keeps most of its descent after releasing Down.
        // Reserve one press followed by the complete vertical coast.
        private static float HoverPressDepth(Player body) => HoverPressDepth(body, out _, out _);

        private static float HoverPressDepth(Player body, out float next, out float acceleration)
        {
            acceleration = body.mount.Acceleration;
            if (body.mount.Type == MountID.CuteFishron && !body.MountFishronSpecial) acceleration *= .5f;
            next = Math.Max(0f, body.velocity.Y) + acceleration;
            return next + CompanionStepSelector.RestDrift(next, acceleration);
        }

        // A lava timer cannot guarantee an exit. Keep the scan local even
        // if another action imparted an unusually large velocity. Only solid
        // cover across the whole drift can hide a pool from a Down input.
        private bool HoverDescentClear(Player body, int move)
        {
            float down = HoverPressDepth(body, out float speed, out float acceleration);
            float vx = body.velocity.X + move * body.runAcceleration;
            float drag = body.runSlowdown * .5f;
            float drift = vx + CompanionStepSelector.RestDrift(vx, drag);
            // Releasing Down leaves the pursuit key held. The horizontal
            // axis can keep accelerating for the entire braking interval,
            // including one native increment across the running cap.
            bool accelerating = vx * move > 0f;
            float cap = Math.Max(Math.Abs(vx), Math.Max(body.maxRunSpeed, body.accRunSpeed) + body.runAcceleration);
            if (acceleration <= 0 || down > 32 * 16f || Math.Abs(drift) > 48 * 16f) return false;
            float feet = body.Bottom.Y, projected = feet, reach = 0;
            int bottom = (int)Math.Floor((feet + down + 1f) / 16f);
            for (int y = (int)feet / 16; y <= bottom; ++y)
            {
                // Only widen as far as the glide can travel before
                // the body clears this row. A wall might stop X earlier.
                while (vx != 0 && speed > 0 && projected < (y + 1) * 16 + body.height)
                {
                    reach += vx;
                    if (accelerating) vx = move * Math.Min(cap, Math.Abs(vx) + body.runAcceleration);
                    else vx = Math.Sign(vx) * Math.Max(0f, Math.Abs(vx) - drag);
                    projected += speed;
                    speed -= acceleration;
                }
                if (speed <= 0 && Math.Abs(reach) < Math.Abs(drift)) reach = drift;
                if (Math.Abs(reach) > 48 * 16f) return false;
                int left = (int)Math.Floor((body.Left.X + Math.Min(reach, 0f)) / 16f);
                int right = (int)Math.Floor((body.Right.X + Math.Max(reach, 0f) - .001f) / 16f);
                bool covered = y * 16 >= feet;
                for (int x = left; x <= right; ++x)
                {
                    TransportCells++;
                    if (!CompanionNativeContact.CollisionTile(x, y)) return false;
                    var tile = Main.tile[x, y];
                    if (tile.liquid > 0 && (tile.shimmer() || tile.lava() && !body.lavaImmune)) return false;
                    covered = covered && WorldGen.SolidTile(tile);
                }
                if (covered) break;
            }
            return true;
        }

        private int stalledRide;
        private Vector2 lastRideFeet;
        private bool landingRide;
        private uint? refusedRide;
        private uint landingStarted;
        private Vector2 landingGoal;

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
            uint now = Main.GameUpdateCount;
            // A blocked descent used to own the ride until a dismount,
            // including after a rendezvous changed the destination. Recheck
            // from the real body when that goal or the attempt expires.
            if (landingRide && (now - landingStarted >= RouteAbandonFrames ||
                Vector2.DistanceSquared(landingGoal, body.Bottom + delta) > RouteGoalShift * RouteGoalShift))
            {
                landingRide = false;
                stalledRide = 0;
            }
            if (!landingRide)
            {
                bool recent = movementDeliveredAt.HasValue && now - movementDeliveredAt.Value <= 1 ||
                    refusedRide.HasValue && now - refusedRide.Value <= 1;
                if (!recent ||
                    Vector2.DistanceSquared(lastRideFeet, body.Bottom) > 4f * 4f ||
                    Math.Abs(delta.Y) < 12 && Math.Abs(delta.X) < 48)
                {
                    stalledRide = 0;
                    lastRideFeet = body.Bottom;
                }
                else if (++stalledRide > 18) landingRide = true;
                if (delta.Y < -24 && body.velocity.Y >= -.1f && !Headroom(body)) landingRide = true;
                if (landingRide)
                {
                    landingStarted = now;
                    landingGoal = body.Bottom + delta;
                }
            }
            return landingRide;
        }

        private bool Corridor(Player body, int width, int height, int side, int ahead)
        {
            var top = body.Bottom - new Vector2(width * .5f + (side < 0 ? ahead : 0), height);
            TransportCells += ((width + ahead) / 16 + 2) * (height / 16 + 2);
            return CompanionMobilityGeometry.TransportSpace(top, width + ahead, height);
        }

        private bool SelectMount(Player body, CompanionMobilitySnapshot state, Vector2 delta, bool wings,
            ref CompanionMobilityFrame frame, Ridge? turn = null)
        {
            var choices = state.MountChoices;
            if (choices == null || choices.Length == 0) return false;
            int side = Math.Sign(delta.X);
            float distance = Math.Abs(delta.X);
            bool climb = !wings && delta.Y < -96f;
            bool swim = state.Wet && (Math.Abs(delta.Y) > 32f || distance > 80f || state.Breath < state.BreathMax / 2);
            bool run = supported && !state.Wet && distance > 240f && Math.Abs(delta.Y) < 48f;
            bool ridgeLift = turn.HasValue;
            bool tight = !ridgeLift && supported && distance > 48 && Math.Abs(delta.Y) < 32 && !Corridor(body, body.width, body.height, side, 42);
            if (!ridgeLift && !climb && !swim && !run && !tight) return false;
            if (!ridgeLift && climb && !swim)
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
                if (ridgeLift)
                {
                    if (!choice.Hover || flight != CompanionMountChoice.UnboundedFlight ||
                        !RiderFitsTurn(body, choice, turn.Value)) continue;
                    score = 100 + choice.RunSpeed;
                }
                else if (tight && choice.Compact && Corridor(body, choice.Width, choice.Height, side, 42))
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
            // A grounded owner's higher lip still needs a vertical turn.
            // Do not pin a hovering pursuit below yesterday's overhang
            // after a flying owner has already passed to the other side.
            if (delta.Y < -16 && !state.Wet && !(state.UnlimitedMountHover && ownerInAir)) frame.Move = 0;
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
