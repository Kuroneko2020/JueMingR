using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        // A local continuation of the same Follow command. The ground graph
        // has no node in empty air outside a cliff. After bumping the ceiling
        // (or finding no takeoff room), try a lateral flight to a real shaft.
        // Do not substitute an airborne manoeuvre for a known walking route.
        private struct AirExit
        {
            internal int Direction, Wings, Stall;
            internal float X, BestX;
            internal bool Climbing;
            internal Vector2 Goal;
            internal bool Active => Wings != 0;
        }

        private AirExit airExit;
        private Point previousExitProbe;
        private int previousExitWings;
        private float previousExitReserve;
        private uint exitProbedAt;
        private const int ExitColumns = 12, ExitRows = 32, ExitReadBudget = 512;
        internal int ExitCells { get; private set; }

        private void TryAirExit(Player body, CompanionMobilitySnapshot state, float dx, float rise)
        {
            if (!state.UnlimitedWings && state.WingTime <= 0f) return;
            Point origin = new Point((int)(body.Center.X / 16f), (int)(lastSupportedFeetY / 16f));
            if (origin == previousExitProbe && previousExitWings == state.Wings &&
                previousExitReserve >= state.WingTime && Main.GameUpdateCount - exitProbedAt < RouteCooldown) return;
            previousExitProbe = origin;
            previousExitWings = state.Wings;
            previousExitReserve = state.WingTime;
            exitProbedAt = Main.GameUpdateCount;
            int first = dx >= 0 ? 1 : -1;
            // Keep a real high exit when dropping would forfeit more than
            // one ordinary jump. A low overhang above a continuous floor
            // can instead be crossed by walking without burning wing time.
            float jumpRise = state.JumpHeight * state.JumpSpeed +
                state.JumpSpeed * state.JumpSpeed / (2 * Math.Max(.02f, Math.Abs(state.Gravity)));
            bool keepHeight = FlightBlocked && !supported && lastSupportedFeetY - body.Bottom.Y > jumpRise;
            float climb = Math.Min(rise, ExitRows * 16f);
            if (ExitStrip(body, body.position - new Vector2(0, climb), body.position, false)) return;
            // Share the same read budget in increasing distance order. A
            // long overhang on the owner's side must not starve the first
            // opening on the opposite side on every retry.
            int stopped = 0;
            for (int n = 1; n <= ExitColumns && stopped != 3; n++)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    if (ExitCells >= ExitReadBudget) return;
                    int bit = 1 << pass;
                    if ((stopped & bit) != 0) continue;
                    int side = pass == 0 ? first : -first;
                    var start = body.position + new Vector2(side * (n - 1) * 16, 0);
                    var next = start + new Vector2(side * 16, 0);
                    if (!ExitStrip(body, start, next, true)) { stopped |= bit; continue; }
                    // Walk under a broad canopy, but don't mistake one
                    // last patch of support for a continuous floor.
                    int floor = (int)Math.Floor((lastSupportedFeetY + .05f) / 16f);
                    int below = (int)Math.Floor((next.X + body.width * .5f) / 16f);
                    if (ExitCells >= ExitReadBudget) return;
                    ExitCells++;
                    byte cell = CompanionRouteGrid.Classify(below, floor);
                    if (cell == CompanionRouteGrid.Unknown) { stopped |= bit; continue; }
                    // A continuous floor usually favours walking, but need
                    // not provide a route up. If real ground attempts have
                    // stalled, the same shaft can start with a reverse walk.
                    if (cell != CompanionRouteGrid.Air && !keepHeight &&
                        (!supported || NoProgressFrames < RetreatAfter)) continue;
                    var top = next - new Vector2(0, climb);
                    if (!ExitStrip(body, top, next, false)) continue;
                    // A second overhang may block this column higher up.
                    // A farther column on this same side can still clear it.
                    if (!TryCrossing(body, next, dx, ref top)) continue;
                    // Budget acceleration from rest as well as cruise speed.
                    // The body still pays the native cost each delivered frame.
                    float travel = Math.Max(n * 16f / Math.Max(1f, state.WingSpeed),
                        (float)Math.Sqrt(2f * n * 16f / Math.Max(.025f, state.WingAcceleration)));
                    if (!state.UnlimitedWings && state.WingTime < travel +
                        (next.Y - top.Y) / Math.Max(1f, state.JumpSpeed) + 8f) { stopped |= bit; continue; }
                    ClearProgram();
                    DiscardRoute();
                    FlightBlocked = false;
                    FlightId = actionId + 1;
                    shaftTop = top.Y;
                    airExit = new AirExit { Direction = side, X = next.X, BestX = body.position.X, Wings = state.Wings, Goal = lastGoal };
                    return;
                }
            }
        }

        // The bank lip may be higher than the owner's footing. Prove a
        // body-wide turn past the local face, without assuming all the
        // terrain between us and a distant owner fits this one manoeuvre.
        private bool TryCrossing(Player body, Vector2 shaft, float dx, ref Vector2 top)
        {
            float span = Math.Abs(shaft.X - body.position.X) + body.width + 16;
            float reach = MathHelper.Clamp(body.position.X + dx - shaft.X, -span, span);
            for (int row = 0; row <= ExitColumns; row++)
            {
                if (ExitStrip(body, top, top + new Vector2(reach, 0), true)) return true;
                if (row == ExitColumns) break;
                var higher = top - new Vector2(0, 16);
                if (!ExitStrip(body, higher, top, false)) return false;
                top = higher;
            }
            return false;
        }

        // Stop on unknown terrain. Check at most two short runs of columns
        // and only their ascent strips, never a second route-sized snapshot.
        private bool ExitStrip(Player body, Vector2 a, Vector2 b, bool horizontal) =>
            ExitCells < ExitReadBudget && (!CompanionZoneMotion.Enabled || !CompanionZoneMotion.Swept(body, a, b)) &&
            LiftClear(body, a, b, horizontal, exitProbe: true);
    }
}
