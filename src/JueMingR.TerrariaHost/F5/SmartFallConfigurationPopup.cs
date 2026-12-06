using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;

namespace JueMingR.TerrariaHost.F5
{
    internal sealed class SmartFallConfigurationPopup
    {
        private readonly MovementControls controls;
        private F5Rect anchor, panel, view, close;
        private readonly F5Rect[] allow = new F5Rect[13], deny = new F5Rect[13];
        private float scroll, rowHeight;
        private int maximum;
        private int pressed = -1;
        private bool captured, pointerOwned;
        private Matrix matrix;
        private Vector2 screen;
        private object font;
        private int skin;
        internal bool Visible => controls.ConfigurationExpanded;
        internal bool OwnsPointer => Visible && pointerOwned;
        internal bool ConsumeLeft { get; private set; }
        internal bool ConsumeWheel { get; private set; }

        internal SmartFallConfigurationPopup(MovementControls controls) { this.controls = controls; }

        internal void Close()
        {
            controls.CloseConfiguration();
            // Geometry changes retire the armed target. Keep capture until the
            // real button-up arrives so that release cannot activate the new layout.
            pressed = -1;
            captured = pointerOwned = false;
            scroll = 0;
            ConsumeWheel = false;
            ConsumeLeft = false;
            wasEscape = false;
        }

        internal void Prepare(F5Rect target, Matrix transform, Vector2 physical, object fontIdentity, int skinGeneration,
            Func<string, float, F5Size> measure)
        {
            if (!Visible) return;
            if (target.Width <= 0 || transform.M11 <= 0 || transform.M22 <= 0)
            { Close(); return; }
            if (panel.Width > 0 && F5PopupPlacement.SameAnchor(anchor, target) && matrix == transform && screen == physical &&
                ReferenceEquals(font, fontIdentity) && skin == skinGeneration) return;

            pressed = -1;
            anchor = target;
            matrix = transform;
            screen = physical;
            font = fontIdentity;
            skin = skinGeneration;
            float logicalWidth = screen.X / matrix.M11;
            float logicalHeight = screen.Y / matrix.M22;
            float width = Math.Min(430, logicalWidth - 24);
            float header = 38;
            rowHeight = Math.Max(27, (float)Math.Ceiling(measure("蜘蛛网", .65f).Height + 8));
            float availableHeight = Math.Max(header + rowHeight, logicalHeight - 24);
            int rows = Math.Max(1, Math.Min(13, (int)((availableHeight - header) / rowHeight)));
            float viewHeight = rows * rowHeight;
            float height = header + viewHeight;
            panel = F5PopupPlacement.Place(anchor, width, height, logicalWidth, logicalHeight);
            close = new F5Rect(panel.Right - 34, panel.Y + 5, 26, 26);
            view = new F5Rect(panel.X + 10, panel.Y + header, panel.Width - 20, viewHeight);
            maximum = Math.Max(0, 13 - rows);
            scroll = Math.Max(0, Math.Min(maximum, scroll));
            LayoutButtons();
        }

        private void LayoutButtons()
        {
            for (int index = 0; index < 13; index++)
            {
                float y = view.Y + (index - scroll) * rowHeight;
                allow[index] = new F5Rect(view.X + 8, y, (view.Width - 28) / 2, rowHeight);
                deny[index] = new F5Rect(allow[index].Right + 12, y, (view.Width - 28) / 2, rowHeight);
            }
        }

        private int Target(Vector2 point)
        {
            if (close.Contains(point.X, point.Y)) return 26;
            if (!view.Contains(point.X, point.Y)) return -1;
            for (int index = 0; index < 13; index++)
            {
                if (allow[index].Contains(point.X, point.Y)) return index * 2;
                if (deny[index].Contains(point.X, point.Y)) return index * 2 + 1;
            }
            return -1;
        }

        internal bool Process(bool active, KeyboardState keys, Vector2 point, bool left, bool newLeft, int wheel,
            Matrix transform, Vector2 physical, object fontIdentity, int skinGeneration,
            Func<string, float, F5Size> measure)
        {
            if (!Visible) return false;
            ConsumeWheel = false;
            ConsumeLeft = false;
            if (!active) { Close(); return false; }
            var target = anchor;
            Prepare(target, transform, physical, fontIdentity, skinGeneration, measure);
            if (!Visible) return false;
            bool inside = panel.Contains(point.X, point.Y);
            bool escape = keys.IsKeyDown(Keys.Escape) && !wasEscape;
            wasEscape = keys.IsKeyDown(Keys.Escape);
            if (!inside && !captured && wheel == 0 && !escape && !newLeft)
            { pointerOwned = false; ConsumeLeft = false; ConsumeWheel = false; return false; }
            if (newLeft && !inside && !captured)
            {
                Close();
                pointerOwned = true;
                ConsumeLeft = true;
                return true;
            }
            pointerOwned = inside || captured || newLeft || escape;
            ConsumeWheel = inside && wheel != 0;
            ConsumeLeft = captured || newLeft;
            if (escape) Close();
            else if (inside && wheel != 0)
            {
                scroll = Math.Max(0, Math.Min(maximum, scroll - Math.Sign(wheel)));
                LayoutButtons();
                pressed = -1;
            }
            else if (newLeft)
            {
                captured = true;
                pressed = Target(point);
            }
            else if (captured && !left)
            {
                int hit = Target(point);
                int action = pressed;
                pressed = -1;
                captured = false;
                if (action == hit)
                {
                    if (action == 26) Close();
                    else if (action >= 0 && action < 26)
                        controls.SetProtection(action / 2, action % 2 == 0);
                }
                pointerOwned = panel.Contains(point.X, point.Y);
                ConsumeLeft = true;
            }
            return true;
        }

        private bool wasEscape;
        internal F5Rect Panel => panel;
        internal F5Rect CloseRect => close;
        internal F5Rect AllowButton(int index) => allow[index];
        internal F5Rect DenyButton(int index) => deny[index];
        internal F5Rect View => view;
        internal bool IsAllowed(int index) => controls.Protection.Allows(index);
        internal bool Enabled => controls.CanEditProtection;
        internal int Scroll => (int)scroll;
        internal int Maximum => maximum;
        internal float RowHeight => rowHeight;
        internal float ThumbHeight => maximum == 0 ? view.Height : Math.Max(18, view.Height * view.Height / (13 * rowHeight));
        internal float ThumbY => maximum == 0 ? view.Y : view.Y + scroll / maximum * (view.Height - ThumbHeight);
        internal bool Contains(Vector2 point) => Visible && panel.Contains(point.X, point.Y);
    }
}
