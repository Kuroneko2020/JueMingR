using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        // A lift borrows the first actual movement id. Only a delivered input
        // and its own post-Update observation can reject that lift. A blocked
        // attempt stays retired until the body has headroom to take off again.
        internal long FlightId { get; private set; }
        internal bool Flying => FlightId != 0 && !FlightBlocked;
        internal bool FlightBlocked { get; private set; }
        internal bool FlightDelivered { get; private set; }
        private bool lifting;
        private float ceilingY;
        private float? shaftTop;
#if DEBUG
        internal int LiftCells { get; private set; }
#endif

        // A fresh job may replace the previous detour when an actual landing
        // differs from the forecast. Do not rush back up through that gap
        // between retiring the old route and polling the replacement.
        private bool HasLiftAlternative =>
            route != null && Vector2.DistanceSquared(lastGoal, route.RequestGoal) <= RouteGoalShift * RouteGoalShift ||
            routeJobId >= 0 && Vector2.DistanceSquared(lastGoal, requestGoal) <= RouteGoalShift * RouteGoalShift;

        private void StopFlight()
        {
            FlightId = 0;
            FlightBlocked = FlightDelivered = false;
            shaftTop = null;
        }

        private static bool CanFly(Player body, CompanionMobilityState native)
        {
            var state = native.Observed;
            return state.WingAbilities && state.WingTimeMax > 0 && !native.AwaitingEquipmentObservation &&
                !state.Wet && !state.Pulley && !state.GrappleAttached && !state.GrappleInFlight &&
                !body.mount.Active && body.gravDir == 1f && !body.shimmering;
        }

        private void ObserveFlight(Player body)
        {
            // A hover or a release near the goal also brings vy to zero.
            // Require the actual ceiling directly against the rising body.
            if (lifting && body.velocity.Y >= -.1f &&
                CompanionNativeContact.TryMove(body, body.position, new Vector2(0f, -2f),
                    CompanionNativeContact.PlatformContact.Geometry(false), false, out var step) &&
                step.Position.Y > body.position.Y - 1.9f)
            {
                ceilingY = body.position.Y;
                FlightBlocked = true;
                shaftTop = null;
            }
            else if (supported) StopFlight();
        }

        private bool Fly(Player body, CompanionMobilitySnapshot state, float dx, float rise,
            Vector2 targetVelocity, bool ownerInAir, ref CompanionMobilityFrame frame)
        {
            if (FlightBlocked && body.position.Y - rise >= ceilingY) StopFlight();
            if (!Flying)
            {
                // A real walk off the lip may hand off to wings. Falling
                // behind a descending owner is not a reason to climb back
                // to yesterday's floor. Leave jump and drop programs intact.
                if (!supported && state.WingTime <= 0f) return false;
                if (committed && (!walkedOff || body.jump > 0 || body.velocity.Y <= 0f || missingContact.HasValue ||
                    targetVelocity.Y > .1f || lastGoalY > lastSupportedFeetY + 1f)) return false;
                if (rise < LiftHeight)
                {
                    // When the owner is already flying across a gap, the
                    // first useful lift is at the last supported stride.
                    // Keep walking across real floors and down steps.
                    if (!supported || FlightBlocked || !ownerInAir || ownerAirFrames < 6 ||
                        Math.Abs(dx) <= acceptance.Horizontal || targetVelocity.Y > .1f || rise < 0f ||
                        !CompanionTerrain.TryStride(body, Math.Sign(dx), out var stride) ||
                        stride.Ground || stride.Wall) return false;
                }
                if (FlightBlocked && !supported) return false;
                // A sloping ceiling changes height at every column. Leaving
                // the previous impact point does not open a shaft. Before a
                // retry, or replacing a live detour (including its walk-off),
                // recheck the whole ascent with today's actual body.
                bool detour = HasLiftAlternative;
                var top = body.position - new Vector2(0f, Math.Min(rise, CompanionRouteGrid.MaxHeight * 16f));
                if (CompanionZoneMotion.Enters(body, body.position, top)) return false;
                if (FlightBlocked || detour)
                {
                    // Only the head enters new cells during ascent. A real
                    // slope or half brick already touching the feet is legal.
                    if (!LiftClear(body, top, body.position, false)) return false;
                    // After a deliberate drop the shaft itself may be clear
                    // while the balcony wall still separates it from the goal.
                    // Give the current route priority until the crossing opens.
                    if (detour)
                    {
                        float gap = Math.Max(0f, Math.Abs(dx) - acceptance.Horizontal);
                        var end = top + new Vector2(Math.Sign(dx) * Math.Min(gap, CompanionRouteGrid.MaxWidth * 16f), 0);
                        if (!LiftClear(body, top, end, true) || CompanionZoneMotion.Enters(body, top, end)) return false;
                    }
                }
                if (supported)
                {
                    // Do not keep launching under a low roof. A genuine walk,
                    // drop or detour must be able to leave the blocked column.
                    const float clearance = 16f;
                    if (!CompanionNativeContact.TryMove(body, body.position, new Vector2(0f, -clearance),
                        CompanionNativeContact.PlatformContact.Geometry(false), false, out var head) ||
                        head.Position.Y > body.position.Y - clearance + .1f) return false;
                }
                // Native landing replenishes the reserve and releases Jump.
                // Never infer a full tank (or an available edge) from contact.
                if (supported && (!body.releaseJump || !state.UnlimitedWings && state.WingTime < state.WingTimeMax))
                    return true;
                ClearProgram();
                // A clear shaft and a clear crossing are not a clear diagonal.
                // Keep the route until the real body reaches the turn. A failed
                // launch can then resume the same detour from the next landing.
                if (detour && rise >= LiftHeight) shaftTop = top.Y;
                else DiscardRoute();
                FlightBlocked = false;
                FlightId = actionId + 1;
            }

            frame.ActionId = pendingAction = ++actionId;
            // Predict the braking distance from this wing's actual run mode.
            // Tracking the owner's velocity keeps an already matched pursuit
            // from alternately tapping opposite directions at high speed.
            float vx = body.velocity.X;
            if (shaftTop.HasValue)
            {
                if (body.position.Y <= shaftTop.Value || !HasLiftAlternative)
                {
                    shaftTop = null;
                    DiscardRoute();
                }
                else
                {
                    dx = 0f;
                    targetVelocity.X = 0f;
                    // Hold the verified turn altitude, not a moving owner's
                    // slightly lower floor. A larger change retires the route
                    // above and immediately returns both axes to live pursuit.
                    rise = body.position.Y - shaftTop.Value;
                }
            }
            float relative = vx - targetVelocity.X;
            float brake = Math.Max(.1f, state.WingSlowdown);
            float error = dx - relative * Math.Abs(relative) / (2f * brake);
            if (Math.Abs(error) > 10f) frame.Move = Math.Sign(error);
            else if (Math.Abs(targetVelocity.X) > 1f && Math.Abs(vx) <= Math.Abs(targetVelocity.X) + .2f)
                frame.Move = Math.Sign(targetVelocity.X);

            float vy = body.velocity.Y;
            // A grounded target's floor is also the lip of its shaft.
            // Levelling even a fraction below that plane pins the feet
            // against the wall. Leave clearance until we can settle nearby.
            bool lip = !ownerInAir && !supported && Math.Abs(vx) < .2f && Math.Abs(dx) > 2f && Math.Abs(rise) < 16f &&
                CompanionNativeContact.TryMove(body, body.position, new Vector2(Math.Sign(dx) * 6f, 0f),
                    CompanionNativeContact.PlatformContact.Geometry(false), false, out var side) && side.Wall;
            bool crossing = !ownerInAir && (Math.Abs(dx) > 52f || lip);
            float altitude = lip || shaftTop.HasValue ? rise + 8f : rise;
            bool ascending = supported || altitude > Math.Max(4f, -vy * 4f);
            // Down+Jump is the real hover chord. Only use it while airborne
            // and still pursuing. Over a grounded owner release to land.
            bool level = !ascending && !supported && state.WingHover && rise >= -24f &&
                (ownerInAir || crossing) && targetVelocity.Y < 2f;
            if ((ascending || level) && (state.WingTime > 0f || state.UnlimitedWings))
            {
                frame.Jump = true;
                frame.Vertical = level ? 1 : state.WingFastAscent && rise > 100f ? -1 : 0;
            }
            GuardBoundary(body, ref frame);
            if (frame.ActionId == 0 && FlightId == actionId) StopFlight();
            return true;
        }

        // Two narrow strips at most, bounded by one route capture in each
        // direction. Platforms admit upward flight. Unknown cells cannot
        // justify discarding a route through already observed terrain.
        private bool LiftClear(Player body, Vector2 a, Vector2 b, bool horizontal)
        {
            int left = (int)Math.Floor(Math.Min(a.X, b.X) / 16f);
            int right = (int)Math.Ceiling((Math.Max(a.X, b.X) + body.width) / 16f);
            int top = (int)Math.Floor(Math.Min(a.Y, b.Y) / 16f);
            int bottom = (int)Math.Ceiling((b.Y + (horizontal ? body.height : 0)) / 16f);
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                {
#if DEBUG
                    LiftCells++;
#endif
                    byte cell = CompanionRouteGrid.Classify(x, y);
                    if (cell == CompanionRouteGrid.Solid || cell == CompanionRouteGrid.Unknown) return false;
                }
            return true;
        }
    }
}
