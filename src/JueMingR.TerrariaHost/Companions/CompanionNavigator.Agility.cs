using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        private enum Traverse { None, Bank, Gap, Platform }
        private Traverse traverse;
        private Vector2 traverseGoal;
        private Point landing;
        private float traverseBest, landingX;
        private int traverseDirection;
        private uint lastGain, lastFailure, dashChecked;
        private int dashBrake;
        private bool cooling;
        // Sum of probe rectangles (including border cells) and individual
        // candidate cells. Native collision internals are not tile probes.
        internal int AgilityCells { get; private set; }

        private void ResetAgility()
        {
            dashBrake = 0;
            traverse = Traverse.None;
            climbShot = climbRelease = 0;
            cooling = false;
        }

        private void MissedTraverse(uint now)
        {
            ResetAgility();
            cooling = true;
            lastFailure = now;
        }

        // Only a real, local opening can supersede the ground selector.
        // Preserve the route and its cursor during an approach. A reversal,
        // failed real ascent or blocked edge returns control to it.
        private bool TryAgility(Player body, CompanionMobilityState native, float dx, float rise, bool wings,
            ref CompanionMobilityFrame frame)
        {
            var state = native.Observed;
            uint now = Main.GameUpdateCount;
            if (body.gravDir != 1f || body.mount.Active || state.Wet || state.Pulley || native.AwaitingEquipmentObservation ||
                missingContact.HasValue || routeMissing.HasValue || CompanionZoneMotion.AtFeet(body, lastGoal)) return false;
            if (traverse != Traverse.None)
            {
                if (!LandingPresent() || Vector2.DistanceSquared(lastGoal, traverseGoal) > RouteGoalShift * RouteGoalShift ||
                    dx * traverseDirection < -16f || supported && (traverse == Traverse.Gap && (body.Center.X - landingX) * traverseDirection >= 0 ||
                    traverse != Traverse.Gap && rise < 24f))
                    ResetAgility();
                else if (traverse != Traverse.Gap ? body.Bottom.Y < traverseBest - 5f :
                    (body.Center.X - traverseBest) * traverseDirection > 5f)
                {
                    traverseBest = traverse == Traverse.Gap ? body.Center.X : body.Bottom.Y;
                    lastGain = now;
                }
                else if (now - lastGain > 55 || supported && traverse != Traverse.Gap &&
                    now - lastGain > 8 && body.Bottom.Y > traverseBest + 16f)
                    MissedTraverse(now);
            }
            if (traverse == Traverse.None)
            {
                if (cooling && now - lastFailure < RouteAbandonFrames || committed || route != null || routeJobId >= 0) return false;
                int side = Math.Sign(dx);
                bool boost = state.ExtraJumps > 0 || state.RocketAvailable;
                if (rise >= LiftHeight && (!wings || !supported && state.WingTime <= 0f) &&
                    (boost || state.WallGrip > 0 || state.HookRange > 0) && (supported || body.velocity.Y >= -1f))
                {
                    if (supported && (boost || state.HookRange > 0) && PlatformAbove(body, rise) && ReachableHeight(state, rise))
                        traverse = Traverse.Platform;
                    else if (side != 0 && CompanionTerrain.TryStride(body, side, 16, out var step) && step.Wall && Headroom(body))
                    {
                        if (!BankAbove(body, state, side, step.Position))
                        {
                            MissedTraverse(now);
                            return false;
                        }
                        traverse = Traverse.Bank;
                    }
                    else return false;
                    traverseBest = body.Bottom.Y;
                }
                else if (supported && (state.CarpetAvailable || boost) && Math.Abs(rise) < 16f && Math.Abs(dx) > 80f &&
                    GapLane(body, state, side, Math.Abs(dx)))
                {
                    traverse = Traverse.Gap;
                    traverseBest = body.Center.X;
                }
                else return false;
                StopFlight();
                ClearProgram();
                traverseGoal = lastGoal;
                traverseDirection = side;
                lastGain = now;
            }
            frame.Move = traverseDirection;
            if (traverse == Traverse.Gap)
            {
                if ((body.Center.X - landingX) * traverseDirection >= 0)
                {
                    ResetAgility();
                    frame.Move = 0;
                    return false;
                }
                frame.Jump = supported ? body.releaseJump : body.jump > 0 || state.CarpetReady ||
                    (state.ExtraJumps > 0 ? state.ReleaseJump && body.velocity.Y >= .5f : state.RocketReady);
            }
            else
            {
                rise = body.Bottom.Y - landing.Y * 16;
                // A hook can renew spent resources but only after an actual
                // attachment. Stop horizontal drift before an aimed shot.
                if (rise >= LiftHeight && state.HookRange > 0 && (state.WallGrip == 0 || traverse == Traverse.Platform) &&
                    state.ExtraJumps == 0 && !state.RocketAvailable && (supported || body.velocity.Y >= -1f))
                {
                    if (StartClimb(body, native, now, ref frame)) return true;
                    if (supported && Math.Abs(body.velocity.X) < .01f)
                    {
                        MissedTraverse(now);
                        frame.Move = 0;
                        return false;
                    }
                }
                // Vanilla resolves the order (wall, jump options, boots).
                // Release between impulses; never advance the state machine
                // from a requested key or an estimated number of jumps.
                if (supported) frame.Jump = body.releaseJump && (state.ExtraJumps > 0 || state.RocketAvailable || state.WallGrip > 0);
                else if (body.jump > 0) frame.Jump = rise > 0;
                else if (rise > 0 && state.Sliding) frame.Jump = state.ReleaseJump;
                else if (rise > 0 && state.ExtraJumps > 0) frame.Jump = state.ReleaseJump && body.velocity.Y >= -1.25f;
                else if (rise > 0 && state.RocketAvailable) frame.Jump = state.RocketReady;
                if (Math.Abs(dx) < 16f || traverse == Traverse.Platform && rise > 0) frame.Move = 0;
            }
            frame.ActionId = pendingAction = ++actionId;
            GuardBoundary(body, ref frame);
            return true;
        }

        private bool PlatformAbove(Player body, float rise)
        {
            if (rise > 48 * 16) return false;
            int x = (int)(body.Center.X / 16f), y = (int)Math.Round(lastGoal.Y / 16f);
            AgilityCells++;
            if (CompanionRouteGrid.Classify(x, y) != CompanionRouteGrid.Platform) return false;
            landing = new Point(x, y);
            return ClearLane(body, new Vector2(body.position.X, y * 16 - body.height - 16));
        }

        private bool LandingPresent()
        {
            AgilityCells++;
            byte cell = CompanionRouteGrid.Classify(landing.X, landing.Y);
            return cell == CompanionRouteGrid.Solid || cell == CompanionRouteGrid.Platform;
        }

        // ExtraJumps is a native option mask, not a jump count. This upper
        // limit rejects impossible climbs; it never grants an actual edge.
        private static bool ReachableHeight(CompanionMobilitySnapshot state, float rise)
        {
            if (state.HookRange > 0 || state.WallGrip > 0 || state.RocketAvailable) return true;
            float jump = CompanionRouteGrid.JumpRise(state);
            float available = jump;
            for (int bits = state.ExtraJumps; bits != 0; bits &= bits - 1)
                available += jump * ((bits & 1) != 0 ? 1f : (bits & 2) != 0 ? 3f : 2f);
            return rise <= available + 8f;
        }

        // Do not spend all the jumps against a blank shaft. Find a real
        // crest and the clear stance on it before lifting. Only inspect the
        // contacted face; a tunnel or distant ledge belongs to the router.
        private bool BankAbove(Player body, CompanionMobilitySnapshot state, int side, Vector2 contact)
        {
            int x = (int)Math.Floor((contact.X + (side > 0 ? body.width + 1 : -1)) / 16f);
            int first = (int)Math.Floor((body.Bottom.Y - 1) / 16f);
            for (int y = first; y >= first - 48; y--)
            {
                AgilityCells++;
                byte cell = CompanionRouteGrid.Classify(x, y);
                if (cell == CompanionRouteGrid.Solid) continue;
                if (cell == CompanionRouteGrid.Unknown || y == first) return false;
                int floor = y + 1;
                float rise = body.Bottom.Y - floor * 16;
                if (rise < LiftHeight || !ReachableHeight(state, rise)) return false;
                var top = new Vector2(body.position.X, floor * 16 - body.height);
                var across = new Vector2(x * 16 + 8 - body.width * .5f, top.Y);
                if (!ClearLane(body, top) || CompanionZoneMotion.Swept(body, top, across)) return false;
                AgilityCells += (body.width / 16 + 2) * (body.height / 16 + 2);
                if (!CompanionMobilityGeometry.ClearBody(across, body.width, body.height)) return false;
                landing = new Point(x, floor);
                return true;
            }
            return false;
        }

        // Start before crossing the lip. Require both a usable landing and
        // a clear lane. A jump or burst covers a shorter span than a carpet.
        private bool GapLane(Player body, CompanionMobilitySnapshot state, int side, float distance)
        {
            int x = (int)(body.Center.X / 16f), y = (int)Math.Round(body.Bottom.Y / 16f);
            int gap = 0;
            for (int offset = 1; offset <= 32 && offset * 16f <= distance; offset++)
            {
                int column = x + side * offset;
                var floor = CompanionRouteGrid.Classify(column, y);
                AgilityCells++;
                if (floor == CompanionRouteGrid.Unknown) return false;
                if (floor == CompanionRouteGrid.Air)
                {
                    if (gap == 0) gap = offset;
                    continue;
                }
                if (gap == 0) { if (offset >= (state.CarpetAvailable ? 4 : 3)) return false; continue; }
                if (offset - gap < 4) return false;
                AgilityCells++;
                var next = CompanionRouteGrid.Classify(column + side, y);
                if (next == CompanionRouteGrid.Air || next == CompanionRouteGrid.Unknown) continue;
                landing = new Point(column, y);
                landingX = column * 16 + 8 + side * 8;
                if (!state.CarpetAvailable)
                {
                    float speed = Math.Min(Math.Abs(body.velocity.X) + 1f, body.maxRunSpeed);
                    float frames = (state.JumpHeight + state.JumpSpeed / Math.Max(.05f, state.Gravity)) * 2.4f;
                    if (speed * frames < Math.Abs(landingX - body.Center.X)) return false;
                }
                var end = new Vector2(landingX - body.width * .5f, body.position.Y - (state.CarpetAvailable ? 112 : 208));
                return ClearLane(body, end);
            }
            return false;
        }

        // Include the whole body above the floor at either end. This short
        // bounding box is intentionally conservative for a fast impulse
        // which cannot be cancelled by changing next frame's direction.
        private bool ClearLane(Player body, Vector2 end)
        {
            var min = Vector2.Min(body.position, end);
            var delta = Vector2.Max(body.position, end) - min;
            int width = body.width + (int)Math.Ceiling(delta.X);
            int height = body.height + (int)Math.Ceiling(delta.Y);
            // Rounding a falling body's fractional height outward from
            // the top would put the sweep inside its solid landing floor.
            if (end.Y > body.position.Y) min.Y = end.Y + body.height - height;
            int cells = (width / 16 + 2) * (height / 16 + 2);
            if (cells > 1024 - AgilityCells) return false;
            AgilityCells += cells;
            return !CompanionZoneMotion.Swept(body, body.position, end) &&
                CompanionMobilityGeometry.ClearBody(min, width, height);
        }

        // DashMovement keeps its impulse until ordinary run speed. Use
        // the native fast/slow decay phases and the weaker airborne brake
        // when falling, then reserve a final ordinary stopping distance.
        // Very slippery or unusual modes can exceed the local lane budget.
        private static int DashSpan(Player body, CompanionMobilitySnapshot state, bool ground, float speed = 0f)
        {
            int type = state.DashType;
            float velocity = type == 2 ? 14.5f : type == 3 ? 21.9f : type == 6 ? 16f : 16.9f;
            if (speed > 0) velocity = speed;
            float distance = velocity;
            float brake = state.RunSlowdown * (ground ? 1f : .5f);
            // Skates clamp slowdown to zero below running speed. Once
            // above it the native dash restores ordinary ground friction.
            if (ground && body.mount.Active && Terraria.ID.MountID.Sets.IsRollerSkates[body.mount.Type] && brake == 0f)
                brake = .2f;
            // Sand boots may lose the extra friction one tile into a dash.
            if (ground && body.runningOnSand) brake = Math.Min(.2f, brake);
            if (!ground && state.Wings > 0) brake = Math.Min(brake, state.WingBaseSlowdown * .5f);
            if (brake <= 0f || body.PortalPhysicsEnabled) return 0;
            bool shield = type == 2 || type == 3;
            for (int i = 0; i < 96 && velocity > body.maxRunSpeed; i++)
            {
                velocity = Math.Max(0f, velocity - brake);
                velocity *= velocity > (type == 3 ? 14f : 12f)
                    ? (shield ? .985f : .992f) : (shield ? .94f : .96f);
                distance += velocity;
            }
            distance += velocity * velocity / (2f * brake);
            return distance > 47 * 16 ? 0 : (int)Math.Ceiling(distance / 16);
        }

        private void OfferDash(Player body, CompanionMobilitySnapshot state, float dx, ref CompanionMobilityFrame frame)
        {
            if (!state.DashReady || frame.ActionId == 0 || frame.Move == 0 || frame.Move * dx < (state.DashType == 2 ? 224f : 300f) ||
                frame.Move * body.velocity.X < -.5f || body.gravDir != 1f || state.Wet || state.Pulley ||
                missingContact.HasValue || routeMissing.HasValue || frame.Activation != CompanionMovementActivation.None ||
                Main.GameUpdateCount - dashChecked < 10 || !supported && !Flying && body.velocity.Y <= 0f) return;
            dashChecked = Main.GameUpdateCount;
            int side = frame.Move;
            int span = DashSpan(body, state, supported);
            if (span == 0 || Math.Abs(dx) < span * 8f) return;
            var end = body.position + new Vector2(side * span * 16, Flying ? -32 : 0);
            if (!ClearLane(body, end)) return;
            if (!Flying)
            {
                int x = (int)(body.Center.X / 16f), floor = (int)Math.Ceiling(body.Bottom.Y / 16f);
                int depth = supported ? 0 : 12;
                if (span + depth + 1 > 1024 - AgilityCells) return;
                for (int n = 0; n <= depth; n++)
                {
                    AgilityCells++;
                    byte cell = CompanionRouteGrid.Classify(x, floor);
                    if (cell == CompanionRouteGrid.Unknown) return;
                    if (cell != CompanionRouteGrid.Air) break;
                    if (n == depth) return;
                    floor++;
                }
                for (int i = 1; i <= span; i++)
                {
                    AgilityCells++;
                    byte cell = CompanionRouteGrid.Classify(x + side * i, floor);
                    if (cell == CompanionRouteGrid.Air || cell == CompanionRouteGrid.Unknown) return;
                }
                if (!supported && !ClearLane(body, new Vector2(end.X, floor * 16 - body.height))) return;
            }
            frame.Dash = side;
        }

        private void BrakeDash(Player body, CompanionMobilitySnapshot state, float dx, ref CompanionMobilityFrame frame)
        {
            int side = Math.Sign(body.velocity.X);
            if (side != dashBrake || Math.Abs(body.velocity.X) <= state.RunSlowdown + state.RunAcceleration)
                dashBrake = 0;
            if (dashBrake != 0)
            {
                frame.Move = -side;
                frame.Jump = false;
                return;
            }
            if (!state.DashActive || Math.Abs(body.velocity.X) <= body.maxRunSpeed) return;
            int span = DashSpan(body, state, true, Math.Abs(body.velocity.X));
            if (span == 0 || span > 1024 - AgilityCells)
            {
                frame.Move = -side;
                frame.Jump = false;
                return;
            }
            int x = (int)(body.Center.X / 16f), floor = (int)Math.Ceiling(body.Bottom.Y / 16f);
            // Reverse input brakes the real forward sweep. A wall behind the
            // body does not prevent slowing before a newly missing floor.
            for (int i = 1; i <= span; i++)
            {
                AgilityCells++;
                byte cell = CompanionRouteGrid.Classify(x + i * side, floor);
                if (cell != CompanionRouteGrid.Air && cell != CompanionRouteGrid.Unknown && dx * side >= span * 16f - 32f) continue;
                // A real gap needs the full braking tail, including the
                // first ordinary steps after dashDelay changes sign.
                if (cell == CompanionRouteGrid.Air || cell == CompanionRouteGrid.Unknown) dashBrake = side;
                frame.Move = -side;
                frame.Jump = false;
                return;
            }
        }
    }
}
