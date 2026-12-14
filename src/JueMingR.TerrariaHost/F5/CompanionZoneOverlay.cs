using System;
using JueMingR.Platform.WorldTargets;
using JueMingR.TerrariaHost.Companions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;

namespace JueMingR.TerrariaHost.F5
{
    // World coordinates throughout. Three sliding rows with one neighbour
    // on either side distinguish actual piece edges from viewport clipping.
    // The immutable map owns connectivity; the overlay only samples it.
    internal sealed class CompanionZoneOverlay : IDisposable
    {
        private struct Cell
        {
            internal ZoneKind Kind;
            internal int Period;
            internal bool Selected;
            internal bool Same(Cell other) => Kind == other.Kind && Selected == other.Selected && Period == other.Period;
        }
        private Cell[] above, row, below;
        private Texture2D atlas;
        private const int Span = 16, AtlasWidth = Span * 16 + 48, Band = 16 + 32 + 48;
        private readonly Color[] ink = new Color[3];
        private static readonly Color Highlight = Color.White * .82f;

        internal void Draw(CompanionZoneMap map, WorldTargetView view, CompanionZoneEditor editor)
        {
            Project(map, view, editor, true);
        }

        internal static int Period(int area) => area < 64 ? 16 : area < 576 ? 32 : 48;

        // Returning the number of projected spans lets the CPU probe exercise
        // the same clipping and run coalescing without initializing a device.
        internal int Project(CompanionZoneMap map, WorldTargetView view, CompanionZoneEditor editor, bool render)
        {
            ZoneKind visible = editor == null ? map.Visible : ZoneKind.All;
            if (!map.Ready || editor == null && (visible & map.Kinds) == 0 || view.Width <= 0 || view.Height <= 0) return 0;
            if (row == null || row.Length < view.Width + 2)
            {
                row = new Cell[view.Width + 2];
                above = new Cell[row.Length];
                below = new Cell[row.Length];
            }
            var box = editor?.Box ?? Rectangle.Empty;
            int hit = editor != null && editor.Pointing && !editor.Painting && !editor.Draft.Holding
                ? map.PieceAt(editor.X, editor.Y) : 0;
            if (render)
                for (int k = 0; k < 3; k++)
                {
                    var c = map.Tint((ZoneKind)(1 << k));
                    // A transparent persistent tint must not hide editable cells.
                    ink[k] = Color.FromNonPremultiplied(c.R, c.G, c.B, editor == null ? c.A : Math.Max(90, (int)c.A));
                }
            ReadRow(above, view.Y - 1);
            ReadRow(row, view.Y);
            int count = 0;
            for (int y = view.Y; y < view.Bottom; y++)
            {
                ReadRow(below, y + 1);
                for (int i = 1; i <= view.Width;)
                {
                    var cell = row[i];
                    if (cell.Kind == ZoneKind.None) { i++; continue; }
                    bool top = !cell.Same(above[i]), bottom = !cell.Same(below[i]);
                    int first = i++;
                    while (i <= view.Width && i - first < Span && cell.Same(row[i]) &&
                        top == !cell.Same(above[i]) && bottom == !cell.Same(below[i])) i++;
                    if (render)
                        DrawSpan(view.X + first - 1, y, i - first, cell, top, bottom,
                            !cell.Same(row[first - 1]), !cell.Same(row[i]));
                    count++;
                }
                var spare = above; above = row; row = below; below = spare;
            }
            if (render && !box.IsEmpty && editor.Painting)
                Outline(box.X * 16, box.Y * 16, box.Width * 16, box.Height * 16,
                    true, true, true, true, editor.Mode == CompanionZoneEditor.Tool.Erase && editor.Brush != ZoneKind.None
                        ? Color.Salmon : Color.White, 0, 2);
            return count;

            void ReadRow(Cell[] cells, int y)
            {
                bool moving = editor != null && editor.Pointing && editor.Draft.Holding;
                for (int j = 0; j <= view.Width + 1; j++)
                {
                    int x = view.X + j - 1;
                    ZoneKind kind = moving ? editor.Draft.PreviewAt(x, y, editor.X, editor.Y) : map.At(x, y) & visible;
                    bool brush = editor != null && editor.Painting && editor.Brush != ZoneKind.None && box.Contains(x, y);
                    if (brush) kind |= editor.Brush;
                    if (kind == ZoneKind.None) { cells[j] = default; continue; }
                    bool moved = moving && editor.Draft.Picked(x - editor.X + editor.Draft.SourceX, y - editor.Y + editor.Draft.SourceY);
                    int size = brush ? box.Width * box.Height : moved ? map.SizeAt(editor.Draft.SourceX, editor.Draft.SourceY) : map.SizeAt(x, y);
                    cells[j] = new Cell
                    {
                        Kind = kind, Period = Period(size),
                        Selected = moved || brush || hit != 0 && map.PieceAt(x, y) == hit
                    };
                }
            }
        }

        private void DrawSpan(int x, int y, int length, Cell cell, bool top, bool bottom, bool left, bool right)
        {
            EnsureAtlas();
            int px = x * 16, py = y * 16, width = length * 16;
            var dest = Screen(px, py, width, 16);
            int inset = 0;
            for (int k = 0; k < 3; k++)
            {
                if (((int)cell.Kind & (1 << k)) == 0) continue;
                int p = cell.Period;
                int band = k * Band + (p == 16 ? 0 : p == 32 ? 16 : 48);
                var source = new Rectangle(px % p, band + py % p, width, 16);
                Main.spriteBatch.Draw(atlas, dest, source, ink[k], 0, Vector2.Zero,
                    Main.LocalPlayer.gravDir == -1 ? SpriteEffects.FlipVertically : SpriteEffects.None, 0);
                Outline(px, py, width, 16, top, bottom, left, right, ink[k] * 1.3f, inset++, 1);
            }
            if (cell.Selected)
            {
                Fill(px, py, width, 16, Color.White * .10f);
                Outline(px, py, width, 16, top, bottom, left, right, Highlight, 0, 2);
            }
        }

        private static Rectangle Screen(int x, int y, int width, int height)
        {
            var position = Main.ReverseGravitySupport(new Vector2(x, y) - Main.screenPosition);
            if (Main.LocalPlayer.gravDir == -1) position.Y -= height;
            return new Rectangle((int)Math.Floor(position.X), (int)Math.Floor(position.Y), width, height);
        }

        private static void Fill(int x, int y, int width, int height, Color color) =>
            Main.spriteBatch.Draw(TextureAssets.MagicPixel.Value, Screen(x, y, width, height), color);

        private static void Outline(int x, int y, int w, int h, bool top, bool bottom, bool left, bool right,
            Color color, int inset, int thickness)
        {
            if (top) Fill(x, y + inset, w, thickness, color);
            if (bottom) Fill(x, y + h - inset - thickness, w, thickness, color);
            if (left) Fill(x + inset, y, thickness, h, color);
            if (right) Fill(x + w - inset - thickness, y, thickness, h, color);
        }

        // White masks only. Repeating source rectangles use world phase,
        // independent of camera, UI scale, piece bounds and user palette.
        internal static Color[] Patterns()
        {
            var pixels = new Color[AtlasWidth * Band * 3];
            for (int kind = 0; kind < 3; kind++)
            {
                int start = kind * Band;
                for (int p = 16; p <= 48; p += 16)
                {
                    for (int y = 0; y < p; y++)
                    for (int x = 0; x < AtlasWidth; x++)
                    {
                        // Stagger the dots: each tile-wide row and column of
                        // a long narrow strip intersects a dot every period,
                        // even at the coarsest scale. Keep centres off lines.
                        int offset = p == 32 ? 11 : 8;
                        float dx = x % 16 + .5f - offset, dy = y % 16 + .5f - offset;
                        if (kind == 0 && x % p / 16 != y / 16) continue;
                        float phase = (kind == 1 ? x + y + 1 : x - y + p) % p;
                        float distance = kind == 0 ? (float)Math.Sqrt(dx * dx + dy * dy) - (1 + p / 18f) :
                            Math.Abs(phase - p / 2f) * .7071f - (.5f + p / 52f);
                        pixels[(start + y) * AtlasWidth + x] = Color.White * MathHelper.Clamp(.5f - distance, 0, 1);
                    }
                    start += p;
                }
            }
            return pixels;
        }

        private void EnsureAtlas()
        {
            var device = Main.spriteBatch.GraphicsDevice;
            if (atlas != null && !atlas.IsDisposed && atlas.GraphicsDevice == device) return;
            Dispose();
            atlas = new Texture2D(device, AtlasWidth, Band * 3);
            try { atlas.SetData(Patterns()); }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            atlas?.Dispose();
            atlas = null;
        }
    }
}
