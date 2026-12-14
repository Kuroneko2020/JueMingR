using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        // The navigator owns only the approach and crossing. The actor's
        // mobility receipt exclusively owns the right to close an opened door.
        private Point doorway;
        private int passage;

        // An owner can turn back before we brake. When the opening is
        // already clear but we are steering back into it, keep it for the
        // return crossing rather than shutting it in front of ourselves.
        internal bool EnteringDoor(CompanionDoor door, Player body) =>
            passage != 0 && doorway == door.Hinge && passage * (door.Target.X - body.Center.X) > 0f;

        private bool CrossDoor(Player body, CompanionMobilityState native, Vector2 goal, int direction,
            ref CompanionMobilityFrame frame)
        {
            int previous = passage;
            passage = 0;
            if (!supported || committed || body.gravDir != 1f || body.mount.Active ||
                native.Observed.Wet || Math.Abs(body.Bottom.Y - goal.Y) > 32f) return false;

            CompanionDoor door = default;
            // The owner's stopping radius may extend through the door. Carry
            // the crossing until the trailing edge clears, even when the owner
            // stops on the opposite threshold. Re-read the actual tiles first.
            if (previous != 0 && CompanionDoor.TryRead(doorway, out var active) && active.Hinge == doorway &&
                (active.Open || (goal.X - active.Target.X) * previous > 0) &&
                (body.Center.X - active.Target.X) * Math.Sign(goal.X - active.Target.X) < body.width / 2f + 21f)
            {
                direction = Math.Sign(goal.X - active.Target.X);
                door = active;
            }
            else
            {
                if (direction == 0) return false;
                int x = (int)Math.Floor(((direction > 0 ? body.Right.X : body.Left.X) + direction * .1f) / 16f);
                int y = (int)Math.Floor(body.Center.Y / 16f);
                // A walking forecast can brake before AtApproach. Look just
                // beyond that braking window, never past another closed wall.
                for (int i = 0; i < 5 && (goal.X - (x * 16 + 8)) * direction > 0; i++, x += direction)
                {
                    if (!CompanionMobilityGeometry.Known(x, y)) return false;
                    var tile = Main.tile[x, y];
                    if (!tile.nactive()) continue;
                    if (tile.type == TileID.ClosedDoor || tile.type == TileID.OpenDoor ||
                        tile.type == TileID.TallGateClosed || tile.type == TileID.TallGateOpen)
                    {
                        if (!CompanionDoor.TryRead(new Point(x, y), out door)) return false;
                        break;
                    }
                    if (CompanionRouteGrid.Classify(x, y) == CompanionRouteGrid.Solid) return false;
                }
            }

            if (door.Family != CompanionDoorFamily.Door && door.Family != CompanionDoorFamily.Gate ||
                (goal.X - door.Target.X) * direction <= 0) return false;
            var aperture = door.Aperture;
            float distance = direction > 0 ? aperture.Left - body.Right.X : body.Left.X - aperture.Right;
            if (distance > 80f || Math.Abs(body.Bottom.Y - aperture.Bottom) > 9f || body.height > aperture.Height ||
                distance > 8f && !DirectApproach(body, (distance - 6f) * direction)) return false;

            // Qualify the exit separately, with actual collision and support
            // including a half-block step down. No tile is cleared to predict
            // motion through the still closed leaf.
            var far = new Vector2(direction > 0 ? aperture.Right : aperture.Left - body.width, aperture.Bottom - body.height);
            if (!CompanionNativeContact.TryMove(body, far, new Vector2(0f, 10f),
                CompanionNativeContact.PlatformContact.Native(body, false, false), false, out var landing) ||
                !landing.Ground || !CompanionMobilityGeometry.ClearBody(landing.Position, body.width, body.height))
            {
                awaitingCell = landing.MissingCell;
                return awaitingCell.HasValue;
            }
            if (!door.Open)
            {
                // InReach includes both possible swing directions. Waiting
                // for its missing section is not a failed open attempt.
                if (Main.netMode == 1)
                {
                    awaitingCell = CompanionMobilityGeometry.FirstUnknownTile(
                        new Vector2(aperture.Left - 32, aperture.Top - 32), new Vector2(aperture.Right + 32, aperture.Bottom + 32));
                    if (awaitingCell.HasValue) return true;
                }
                if (!door.SwingClear(direction) && !door.SwingClear(-direction)) return false;
                if (native.Action == CompanionMovementActivation.Door && native.Target == door.Target &&
                    native.Result == CompanionMobilityResult.Rejected && Main.GameUpdateCount - native.Started < RouteCooldown)
                    return false;
            }

            doorway = door.Hinge;
            passage = direction;
            ClearProgram();
            if (route != null || routeJobId >= 0 || routeMissing.HasValue) DiscardRoute();
            frame.ActionId = pendingAction = ++actionId;
            if (door.Open || !door.AtApproach(body, direction)) frame.Move = direction;
            else if (!native.AwaitingEquipmentObservation && native.Result != CompanionMobilityResult.Started)
            {
                frame.Activation = CompanionMovementActivation.Door;
                frame.WorldX = door.Target.X;
                frame.WorldY = door.Target.Y;
                frame.Sequence = ++sequence;
                frame.DoorPass = direction;
                frame.DoorFamily = door.Family;
            }
            GuardBoundary(body, ref frame);
            return true;
        }
    }
}
