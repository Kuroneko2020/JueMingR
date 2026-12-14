using System;
using JueMingR.TerrariaHost.Companions;
using JueMingR.TerrariaHost.Items;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameInput;

namespace JueMingR.TerrariaHost.F5
{
    internal sealed class CompanionZoneToolbar : IDisposable
    {
        private static readonly string[] Names =
            { "禁止拆建", "禁止交互", "禁止进入", "添加", "擦除", "移动", "删除", "撤销", "确认", "取消" };
        private readonly ItemsRenderer renderer = new ItemsRenderer { ScaledTextOutline = true };
        private readonly F5Element[] buttons = new F5Element[Names.Length];
        private readonly F5Size[] sizes = new F5Size[Names.Length];
        private F5Rect panel, message;
        private Matrix matrix;
        private Vector2 screen;
        private int generation;
        private bool presented;
        private CompanionZoneEditor editor;
        private readonly Action draw;
        internal CompanionZoneToolbar() { draw = DrawPanel; }
        internal bool Current => presented && screen == PlayerInput.OriginalScreenSize && matrix == Main.UIScaleMatrix &&
            renderer.ResourcesCurrent && generation == renderer.Generation;

        internal int Hit(Vector2 point)
        {
            if (!panel.Contains(point.X, point.Y)) return CompanionZoneEditor.World;
            for (int i = 0; i < buttons.Length; i++)
                if (buttons[i].Rect.Contains(point.X, point.Y)) return i;
            return CompanionZoneEditor.Gap;
        }

        // UI-logical coordinates only. Rebuild measured cells on font, scale
        // or viewport changes; all hit tests use the last presented layout.
        internal void Layout(Vector2 physical, Matrix transform, Func<string,float,F5Size> measure)
        {
            float w = physical.X / transform.M11, h = physical.Y / transform.M22;
            float length = 0, height = 32;
            for (int i = 0; i < Names.Length; i++)
            {
                sizes[i] = measure(Names[i], .7f);
                length += GapBefore(i) + Width(i);
                height = Math.Max(height, sizes[i].Height + 12);
            }
            float available = w - 32;
            int split = length <= available ? Names.Length : 5;
            float first = 0, second = 0;
            for (int i = 0; i < Names.Length; i++)
                if (i < split) first += Width(i) + GapBefore(i);
                else second += Width(i) + (i == split ? 0 : GapBefore(i));
            float width = Math.Max(first, second) + 16;
            float total = 16 + height + (second > 0 ? height + 4 : 0);
            panel = new F5Rect((w - width) / 2, h - total - 14, width, total);
            message = new F5Rect(8, panel.Y - 32, w - 16, 30);
            float x = (w - first) / 2, y = panel.Y + 8;
            for (int i = 0; i < Names.Length; i++)
            {
                if (i == split) { x = (w - second) / 2; y += height + 4; }
                else x += GapBefore(i);
                var rect = new F5Rect(x, y, Width(i), height);
                buttons[i] = new F5Element(F5ElementKind.Button, rect, Names[i], sizes[i], .7f, F5Command.None);
                x += rect.Width;
            }
            matrix = transform; screen = physical; generation = renderer.Generation;
        }

        private float Width(int index) => Math.Max(38, sizes[index].Width + 16);
        private static int GapBefore(int index) => index == 0 ? 0 : index == 3 || index == 5 || index == 7 || index == 8 ? 12 : 4;

        internal void Draw(CompanionZoneEditor current, Func<string,float,F5Size> measure)
        {
            if (!renderer.Refresh()) { presented = false; return; }
            if (!Current || editor != current)
            {
                current.Suspend();
                Layout(PlayerInput.OriginalScreenSize, Main.UIScaleMatrix, measure);
            }
            editor = current;
            renderer.Pass(matrix, new F5Rect(0, 0, screen.X / matrix.M11, screen.Y / matrix.M22), draw);
            presented = true;
        }

        private void DrawPanel()
        {
            renderer.Panel(panel);
            string text = CompanionZones.Error;
            if (editor.Draft.Holding && editor.Pointing && !editor.Draft.CanDrop(editor.X, editor.Y))
                text = "超出世界边界，请换个位置。";
            if (!string.IsNullOrEmpty(text)) renderer.Text(text, message, Color.White);
            for (int i = 0; i < buttons.Length; i++)
            {
                var b = buttons[i];
                renderer.Button(b, editor.Selected(i), !CompanionZones.Saving && editor.Enabled(i) &&
                    (i != 8 || CompanionZones.CanEdit), false, editor.Hover == i, editor.Armed == i);
                if (i < 3)
                {
                    var r = b.Rect;
                    var color = editor.Draft.Map.Tint((ZoneKind)(1 << i));
                    Main.spriteBatch.Draw(Terraria.GameContent.TextureAssets.MagicPixel.Value,
                        new Rectangle((int)r.X + 4, (int)r.Y + 2, (int)r.Width - 8, 2), new Color(color.R, color.G, color.B));
                }
            }
        }

        public void Dispose()
        {
            presented = false; editor = null;
            renderer.Dispose();
        }
    }
}
