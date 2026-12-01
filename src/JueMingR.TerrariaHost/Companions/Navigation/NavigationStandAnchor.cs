using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // A point destination keeps its authorized pose even when the current
    // body needs a slightly different native contact to stand there.
    internal readonly struct NavigationStandAnchor
    {
        internal readonly Vector2 Feet;
        internal readonly float Gravity;
        internal readonly bool? Grounded;
        private readonly bool observedPose;

        internal NavigationStandAnchor(Vector2 feet, float gravity, bool? grounded, bool observedPose = false)
        { Feet = feet; Gravity = gravity; Grounded = grounded; this.observedPose = observedPose; }

        internal int WidthSamples(Player body) => Math.Max(0, (int)Math.Min(body.width * .5f - .1f, 12f)) * 2 + 1;

        internal bool TryFooting(Player body, float x, out Vector2 feet, out Point? missing)
        {
            feet = default;
            missing = null;
            // Every alternative body still occupies the original point's
            // column. A nearby wall cannot substitute a pose on its far side.
            if (Math.Abs(x - Feet.X) >= body.width * .5f || Grounded == true && body.gravDir != Gravity) return false;
            const float border = 640f; // Player.BordersMovement
            float gravity = body.gravDir < 0 ? -1f : 1f;
            // A captured native pose with missing contacts has not proved an
            // airborne receiving region. After the section loads, retain the
            // original contact plane unless the sender was observed airborne.
            bool onContactPlane = Grounded == true || observedPose && !Grounded.HasValue;
            var position = CompanionNativeContact.TopLeft(body, new Vector2(x, Feet.Y));
            if (position.X < Main.leftWorld + border || position.X + body.width > Main.rightWorld - border ||
                position.Y < Main.topWorld + border || position.Y + body.height > Main.bottomWorld - border) return false;
            var platforms = CompanionNativeContact.PlatformContact.Geometry(gravity > 0);
            if (!CompanionNativeContact.TryMove(body, position, Vector2.Zero, platforms, false, out var initial))
            {
                missing = initial.MissingCell;
                return false;
            }
            // A slope can correct the initial contact by a fraction. The
            // original column and the first one-way receiving plane still own it.
            if (Math.Abs(initial.Position.X - position.X) > .05f ||
                Math.Abs(initial.Position.Y - position.Y) > Math.Abs(x - Feet.X) + 2f) return false;
            position = initial.Position;
            float remaining = onContactPlane ? Math.Abs(x - Feet.X) + 2f : 160f;
            while (remaining > 0f)
            {
                float stride = Math.Min(remaining, 8f);
                if (!CompanionNativeContact.TryMove(body, position, new Vector2(0f, gravity * stride), platforms, false, out var next))
                {
                    missing = next.MissingCell;
                    return false;
                }
                if (Math.Abs(next.Position.X - position.X) > .05f ||
                    CompanionMobilityGeometry.TouchesLava(next.Position, body.width, body.height) ||
                    CompanionMobilityGeometry.TouchesShimmer(next.Position, body.width, body.height)) return false;
                position = next.Position;
                if (next.Ground)
                {
                    feet = position + new Vector2(body.width * .5f, gravity > 0 ? body.height : 0);
                    return !onContactPlane || Math.Abs(feet.Y - Feet.Y) <= Math.Abs(x - Feet.X) + 2f;
                }
                remaining -= stride;
            }
            return false;
        }

        internal bool Receives(Player body, Vector2 selected, out Point? missing)
        {
            if (!TryFooting(body, selected.X, out var current, out missing) ||
                Vector2.DistanceSquared(current, selected) > .25f) return false;
            return CompanionNativeContact.ObservedSupport(body) && CompanionGroundRun.ConnectGroundTarget(body, current);
        }
    }
}
