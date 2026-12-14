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

        private void StopFlight()
        {
            FlightId = 0;
            FlightBlocked = FlightDelivered = false;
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
                if (FlightBlocked)
                {
                    // Do not launch repeatedly into the same upper slab.
                    // Check only the last contact height at today's column.
                    // Horizontal progress or an edited roof reopens the lift.
                    if (!supported) return false;
                    var atRoof = new Vector2(body.position.X, ceilingY);
                    if (body.position.Y >= ceilingY && body.position.Y - rise < ceilingY &&
                        (!CompanionNativeContact.TryMove(body, atRoof, new Vector2(0, -2f),
                        CompanionNativeContact.PlatformContact.Geometry(false), false, out var probe) ||
                        probe.Position.Y > ceilingY - 1.9f)) return false;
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
                ClearProgram();
                DiscardRoute();
                // Native landing replenishes the reserve and releases Jump.
                // Never infer a full tank (or an available edge) from contact.
                if (supported && (!body.releaseJump || !state.UnlimitedWings && state.WingTime < state.WingTimeMax))
                    return true;
                FlightBlocked = false;
                FlightId = actionId + 1;
            }

            frame.ActionId = pendingAction = ++actionId;
            // Predict the braking distance from this wing's actual run mode.
            // Tracking the owner's velocity keeps an already matched pursuit
            // from alternately tapping opposite directions at high speed.
            float vx = body.velocity.X;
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
            float altitude = lip ? rise + 8f : rise;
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
    }
}
