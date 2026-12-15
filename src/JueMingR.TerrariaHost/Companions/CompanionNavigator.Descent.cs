using System;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        // The first frame was selected from this exact body. A later launch
        // may have lost life, gear, support, or a clear shaft since selection.
        // Validate the chosen controls only at the actual exit. Re-ranking
        // every departure loses a good coast near a zone and can replace
        // a winged walk-off with a jump when its floor disappears.
        private bool RecheckDeparture(Player body, CompanionMobilitySnapshot state)
        {
            if (!supported || programFrame == 0 || program.Predicted == null || programFrame >= program.Length)
                return false;
            var pose = MotionStart(body);
            var parameters = CompanionMotionBody.ForNavigator(body, state);
            for (int tick = 0; tick < CompanionStepSelector.MaxHorizon; tick++)
            {
                int index = programFrame + tick;
                var input = index < program.Length ? CompanionStepSelector.InputAt(program, index) : default;
                if (input.Down && (pose.Position.Y - program.Predicted[0].Y) * body.gravDir > 16f)
                    input = default;
                var from = pose.Position;
                if (!CompanionMotionForecast.Step(parameters, input, ref pose, out _, out bool ground) ||
                    CompanionZoneMotion.Enters(body, from, pose.Position) ||
                    CompanionFallSafety.DangerousLiquid(body, pose.Position)) return true;
                if (ground) return tick != 0 && CompanionFallSafety.LandingLoss(body, pose.Position, pose.FallStart) >= body.statLife;
            }
            return !CompanionFallSafety.CanContinueFlight(body, state) &&
                !CompanionFallSafety.CanFinishDescent(body, parameters, pose);
        }

        private static CompanionMotionState MotionStart(Player body) => new CompanionMotionState
        {
            Position = body.position, Velocity = body.velocity, Jump = body.jump,
            ReleaseJump = body.releaseJump, StairFall = body.stairFall, FallStart = body.fallStart
        };

        // ThreatField ranks enemy contacts only. A rejected jump must not
        // silently turn into a horizontal acceleration over a lethal edge.
        private static void GuardEscape(Player body, CompanionMobilitySnapshot state, bool jumpClear,
            ref CompanionMobilityFrame frame)
        {
            if (jumpClear && body.releaseJump && EscapeLanding(body, state, frame.Move, true))
            {
                frame.Jump = true;
                return;
            }
            if (frame.Move == 0 || EscapeLanding(body, state, frame.Move, false)) return;
            frame.Move = 0;
            // If already moving into the gap, brake against that velocity.
            // Never start a fresh move in the opposite direction from rest.
            if (Math.Abs(body.velocity.X) > body.runSlowdown)
                frame.Move = -Math.Sign(body.velocity.X);
        }

        private static bool EscapeLanding(Player body, CompanionMobilitySnapshot state, int direction, bool jump)
        {
            var parameters = CompanionMotionBody.ForNavigator(body, state);
            var pose = MotionStart(body);
            bool left = false;
            // A persistent threat can keep steering the entire jump. For a
            // stride, reserve its braking room before the next decision.
            for (int tick = 0; tick < CompanionStepSelector.MaxHorizon; tick++)
            {
                var input = new CompanionMotionInput((jump || tick == 0) && direction < 0, (jump || tick == 0) && direction > 0,
                    jump && (tick == 0 || pose.Jump > 0), false, false);
                var from = pose.Position;
                if (!CompanionMotionForecast.Step(parameters, input, ref pose, out _, out bool grounded) ||
                    CompanionZoneMotion.Enters(body, from, pose.Position) ||
                    CompanionFallSafety.DangerousLiquid(body, pose.Position)) return false;
                if (!grounded) left = true;
                else if (left) return CompanionFallSafety.LandingLoss(body, pose.Position, pose.FallStart) < body.statLife;
                else if (Math.Abs(pose.Velocity.X) <= parameters.RunSlow) return true;
            }
            return false;
        }
    }
}
