using System;
using JueMingR.Features.Exploration;
using JueMingR.TerrariaHost.Guidance;
using JueMingR.TerrariaHost.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;

namespace JueMingR.TerrariaHost.Map
{
    // Up to three live tracks, projected against the camera of this Draw.
    // Use the existing game's inverse zoom for screen-sized labels and arrows.
    internal sealed class MapSearchWorld
    {
        private readonly GuidanceText[] names = { new GuidanceText(), new GuidanceText(), new GuidanceText() };
        private readonly GuidanceText[] distances = { new GuidanceText(), new GuidanceText(), new GuidanceText() };
        private readonly Rectangle[] reserved = new Rectangle[4];
        private Texture2D arrow;
        private int occupied;
        internal void Clear() { arrow?.Dispose(); arrow = null; }

        internal void Draw(MapSearchSession search, GuidanceWorldLayer guidance)
        {
            if (!search.Current || !WorldPresentation.CanDraw || Main.LocalPlayer.dead || Main.GameViewMatrix == null) return;
            var zoom = Main.GameViewMatrix.ZoomMatrix;
            if (!(zoom.M11 > 0 && zoom.M22 > 0)) return;
            var inverse = Matrix.Invert(zoom);
            var player = GuidanceWorldLayer.Project(Main.LocalPlayer.Center, zoom);
            var tracks = search.Selection.Tracking;
            occupied = 0;
            if (guidance != null && !guidance.MerchantBounds.IsEmpty) reserved[occupied++] = guidance.MerchantBounds;
            int width = Main.screenWidth, height = Main.screenHeight;
            for (int i = 0; i < tracks.Count; ++i)
            {
                var track = tracks[i];
                if (!track.Target.Visible || track.Distance < 0) continue;
                var point = GuidanceWorldLayer.Project(new Vector2(track.X * 16, track.Y * 16), zoom);
                if (track.Target.IsNpc)
                {
                    if (point.X >= 0 && point.X < width && point.Y >= 0 && point.Y < height) continue;
                }
                else if (Highlight(track.Target, zoom, inverse, width, height)) continue;
                Edge(track, i, point - player, inverse, width, height);
            }
        }

        private static bool Highlight(MapSearchTarget target, Matrix zoom, Matrix inverse, int width, int height)
        {
            bool visible = false;
            var pixel = TextureAssets.MagicPixel.Value;
            var batch = Main.spriteBatch;
            var source = new Rectangle(0, 0, 1, 1);
            var color = Color.LightGreen;
            var size = new Vector2(16 * zoom.M11, 16 * zoom.M22);
            foreach (var cell in target.Members)
            {
                var corner = GuidanceWorldLayer.Project(new Vector2(cell.X * 16 + 8, cell.Y * 16 + 8), zoom) - size * .5f;
                if (corner.X >= width || corner.Y >= height || corner.X + size.X <= 0 || corner.Y + size.Y <= 0) continue;
                visible = true;
                Vector2 start = Vector2.Transform(corner, inverse);
                var horizontal = new Vector2(16, 2 * inverse.M22);
                var vertical = new Vector2(2 * inverse.M11, 16);
                batch.Draw(pixel, start, source, color * .22f, 0, Vector2.Zero, new Vector2(16), SpriteEffects.None, 0);
                batch.Draw(pixel, start, source, color, 0, Vector2.Zero, horizontal, SpriteEffects.None, 0);
                batch.Draw(pixel, start, source, color, 0, Vector2.Zero, vertical, SpriteEffects.None, 0);
                batch.Draw(pixel, start + new Vector2(0, 16 - horizontal.Y), source, color, 0, Vector2.Zero, horizontal, SpriteEffects.None, 0);
                batch.Draw(pixel, start + new Vector2(16 - vertical.X, 0), source, color, 0, Vector2.Zero, vertical, SpriteEffects.None, 0);
            }
            return visible;
        }

        private void Edge(TrackedLocation track, int i, Vector2 direction, Matrix inverse, int width, int height)
        {
            var font = FontAssets.MouseText?.Value;
            if (font == null || direction == Vector2.Zero) return;
            float scale = MathHelper.Clamp(Main.UIScaleMatrix.M11 * .7f, .65f, 1f);
            var name = names[i];
            var distance = distances[i];
            name.Prepare(font, track.Target.Name, scale, Math.Min(160, width / 4));
            distance.Prepare(font, track.DistanceText, scale, 116);
            int w = (int)Math.Ceiling(Math.Max(name.Width, distance.Width)) + 36;
            int h = (int)Math.Ceiling(name.Height + distance.Height) + 6;
            var rect = Place(direction, width, height, w, h, reserved, occupied);
            reserved[occupied++] = rect;
            var batch = Main.spriteBatch;
            if (arrow == null || arrow.IsDisposed || !ReferenceEquals(arrow.GraphicsDevice, batch.GraphicsDevice))
            {
                Clear();
                arrow = WorldTargets.WorldTargetWorldLayer.CreateArrow(batch.GraphicsDevice);
            }
            var position = new Vector2(rect.X + 15, rect.Center.Y);
            float angle = (float)Math.Atan2(direction.Y * inverse.M22, direction.X * inverse.M11);
            batch.Draw(arrow, Vector2.Transform(position, inverse), null, Color.LightGreen, angle, new Vector2(10),
                new Vector2(inverse.M11, inverse.M22), SpriteEffects.None, 0);
            var center = new Vector2(rect.X + 32 + (w - 36) * .5f, rect.Y + 3);
            name.Draw(batch, center - new Vector2(name.Width * .5f, 0), inverse, Color.LightGreen);
            distance.Draw(batch, center + new Vector2(-distance.Width * .5f, name.Height), inverse, Color.White);
        }

        internal static Rectangle Place(Vector2 direction, int width, int height, int w, int h, Rectangle[] reserved, int count)
        {
            float dx = Math.Max(1, (width - w) * .5f - 8), dy = Math.Max(1, (height - h) * .5f - 8);
            float sx = Math.Abs(direction.X) / dx, sy = Math.Abs(direction.Y) / dy;
            var pos = new Vector2((width - w) * .5f, (height - h) * .5f) + direction / Math.Max(sx, sy);
            var origin = new Rectangle((int)pos.X, (int)pos.Y, w, h);
            // Try the nearest free interval along this edge, then the adjacent
            // edge near corners. No per-frame collection or full-screen search.
            for (int axis = 0; axis < 2; axis++)
            {
                bool vertical = axis == 0 ? sx >= sy : sx < sy;
                for (int j = 0; j <= 2 * count + 2; ++j)
                {
                    var candidate = origin;
                    int offset = ((j + 1) / 2) * (j % 2 == 0 ? 1 : -1);
                    if (vertical) candidate.Y = Math.Max(8, Math.Min(height - h - 8, candidate.Y + offset * (h + 6)));
                    else candidate.X = Math.Max(8, Math.Min(width - w - 8, candidate.X + offset * (w + 6)));
                    int k = 0;
                    while (k < count && !reserved[k].Intersects(candidate)) k++;
                    if (k == count) return candidate;
                }
            }
            return origin;
        }
    }
}
