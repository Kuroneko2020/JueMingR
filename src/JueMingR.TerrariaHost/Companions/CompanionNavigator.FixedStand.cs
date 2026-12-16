using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        internal uint? FixedOwnerProjectionAt { private get; set; }

        // Unlike a follow rendezvous, a fishing bank must support the actor.
        // Down can pass straight through that very platform. Approach from
        // above, release early, then prove the unmounted contact before asking
        // to dismount. TryEnvironment still guards the descent and delivery.
        private bool TryFishingDeck(Player body, CompanionMobilitySnapshot state, Vector2 goal,
            ref CompanionMobilityFrame frame)
        {
            float gap = goal.X - body.Bottom.X;
            if (acceptance.Kind != NavigationGoalKind.FishingStand || state.Wet || !state.UnlimitedMountHover ||
                supported || Math.Abs(gap) > 24f) return false;
            var cell = goal.ToTileCoordinates();
            if (CompanionRouteGrid.Classify(cell.X, cell.Y) != CompanionRouteGrid.Platform) return false;
            float depth = goal.Y - body.Bottom.Y;
            if (depth < 0) return false;
            // Ride's ordinary horizontal dead band can leave the whole body
            // beside a narrow deck. Align the landing before releasing hover.
            float drift = CompanionStepSelector.RestDrift(body.velocity.X, body.runSlowdown * .5f);
            if (Math.Abs(gap - drift) > acceptance.Horizontal)
            {
                int direction = Math.Sign(gap - drift);
                if (!Corridor(body, body.width, body.height, direction, (int)Math.Ceiling(Math.Abs(gap)))) return false;
                frame.Move = direction;
            }
            else if (depth <= 2f && Math.Abs(body.velocity.X) < .01f && CanLandOnDeck(body, state))
                frame.Activation = CompanionMovementActivation.Dismount;
            else if (body.velocity.Y >= -.01f && HoverPressDepth(body) < depth - 1f)
                frame.Vertical = 1;
            return true;
        }

        // A capped search is inconclusive. Only use separate completed
        // requests without intervening physical progress to try a new pose.
        internal bool FixedStandSearchLimited(Vector2 feetGoal) =>
            hasGoal && lastGoal == feetGoal && requestGoal == feetGoal && acceptance.Kind == NavigationGoalKind.FixedStand &&
            supported && !TemporaryControl && !committed && route == null && routeJobId < 0 &&
            NoProgressFrames >= RouteAbandonFrames && QueryStatus == NavigationQueryStatus.NeedsMoreRegion;

        // FindExactTaskFooting may have used the unmounted or compact box.
        // Recheck live terrain and ownership near the goal. No route, body
        // size or arrival is credited until the native player changes shape.
        private bool TryFixedStand(Player body, CompanionMobilityState native, Vector2 feetGoal,
            ref CompanionMobilityFrame frame)
        {
            var state = native.Observed;
            // A short jump can change the receiving side before our first
            // jump lands. Wait only at a close obstacle, without interrupting
            // a committed action, or postponing a sustained hover indefinitely.
            if (FixedOwnerProjectionAt is uint projected && Main.GameUpdateCount - projected < IgnoreAirborneFrames &&
                supported && !committed && body.gravDir == 1f && !body.mount.Active && !state.Wet && !state.Controlled &&
                !state.GrappleAttached && !state.GrappleInFlight && Vector2.DistanceSquared(body.Bottom, feetGoal) <= 64 * 64 &&
                (Math.Abs(body.Bottom.Y - feetGoal.Y) > acceptance.Vertical || !DirectApproach(body, feetGoal.X - body.Bottom.X)))
            {
                ClearProgram();
                GuardBoundary(body, ref frame);
                return true;
            }
            if (body.gravDir != 1f || body.IsRidingTracks || state.Controlled || state.Wet || state.Shimmer ||
                state.GrappleAttached || state.GrappleInFlight || state.HandBusy || native.AwaitingEquipmentObservation ||
                !body.mount.Active && (!supported || state.MountChoices == null || state.MountChoices.Length == 0) ||
                Vector2.DistanceSquared(body.Bottom, feetGoal) > 256 * 256) return false;
            if (transportSequence != 0 && native.Sequence == transportSequence && native.Result == CompanionMobilityResult.Rejected)
            {
                transportBackoff = Main.GameUpdateCount;
                transportSequence = 0;
            }
            if (transportBackoff.HasValue && Main.GameUpdateCount - transportBackoff.Value < 60) return false;

            bool Fits(int width, int height) => CompanionMobilityGeometry.TransportSpace(
                feetGoal - new Vector2(width * .5f, height), width, height);
            Point cell = feetGoal.ToTileCoordinates();
            bool hoverDeck = body.mount.Active && state.MountHover &&
                CompanionRouteGrid.Classify(cell.X, cell.Y) == CompanionRouteGrid.Platform;
            if (!hoverDeck && Fits(body.width, body.height)) return false;
            if (body.mount.Active)
            {
                if (!CompanionMobilityGeometry.DismountFits(body)) return false;
                if (!Fits((int)body.DefaultSize.X, (int)body.DefaultSize.Y))
                {
                    // A tall mount may need to give way to an available
                    // compact form. Commit only the dismount now and inspect
                    // the live body and inventory again after that receipt.
                    bool compact = false;
                    if (state.MountChoices != null && !body.noItems && !body.cursed)
                        foreach (var choice in state.MountChoices)
                            if (choice.Compact && choice.Type != body.mount.Type && choice.SourceCurrent(body) &&
                                Fits(choice.Width, choice.Height)) { compact = true; break; }
                    if (!compact) return false;
                }
                if (supported && state.CanDismount && Math.Abs(body.velocity.Y) <= .5f)
                    frame.Activation = CompanionMovementActivation.Dismount;
                else
                {
                    // Descend only onto a known solid support directly under
                    // this hover. Down through a platform would lose the deck.
                    if (!state.MountHover || body.velocity.Y < -.1f || !TryFixedLanding(body, out float depth)) return false;
                    if (CompanionNativeContact.DropDown(body, false, 0, depth,
                        Math.Max(0, body.velocity.Y))) frame.Vertical = 1;
                }
            }
            else
            {
                if (body.noItems || body.cursed) return false;
                foreach (var choice in state.MountChoices)
                {
                    if (!choice.Compact || !choice.SourceCurrent(body) || !Fits(choice.Width, choice.Height) ||
                        !CompanionMobilityGeometry.MountFits(body, choice.Type)) continue;
                    using (CompanionCollisionScope.Save()) if (!body.mount.CanMount(choice.Type, body)) continue;
                    frame.Activation = CompanionMovementActivation.QuickMount;
                    frame.MountTypePlusOne = choice.Type + 1;
                    frame.ItemSlot = choice.ItemSlot;
                    break;
                }
                if (frame.Activation == CompanionMovementActivation.None) return false;
            }
            ClearProgram();
            frame.ActionId = pendingAction = ++actionId;
            if (frame.Activation != CompanionMovementActivation.None) frame.Sequence = transportSequence = ++sequence;
            GuardBoundary(body, ref frame);
            return true;
        }

        private static bool TryFixedLanding(Player body, out float depth)
        {
            // TileCollision surveys the current footprint's neighbours. A
            // single long probe can skip the very floor we want to land on.
            depth = 0;
            Vector2 at = body.position;
            for (int n = 0; n < 4; ++n)
            {
                if (!CompanionNativeContact.TryMove(body, at, new Vector2(0, 8),
                    CompanionNativeContact.PlatformContact.Geometry(true), false, out var step) ||
                    step.Position.X != at.X || step.Position.Y < at.Y ||
                    CompanionZoneMotion.Enters(body, at, step.Position) ||
                    !CompanionMobilityGeometry.ClearBody(step.Position, body.width, body.height)) return false;
                at = step.Position;
                if (!step.Ground) continue;
                depth = at.Y - body.position.Y;
                return depth > 0 && !step.WaterSurface && CompanionNativeContact.Supported(body, at, platforms: false);
            }
            return false;
        }
    }
}
