using System;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.F5
{
    internal sealed partial class CompanionWindow
    {
        private void ToggleNursePaymentPopup(CompanionProfile profile, Control anchor)
        {
            bool close = nursePaymentPopup.Visible;
            nursePaymentPopup.Close();
            if (close) return;
            nursePaymentAnchor = anchor;
            nursePaymentPopup.Open(profile, anchor);
        }

        private sealed class NursePaymentPopup
        {
            private enum Hit { None, Close, Allow, Deny }

            private readonly CompanionWindow window;
            private Guid owner, profile;
            private long epoch, session, activation;
            private F5Rect panel, title, explanation, close, allow, deny, anchorRect;
            private Matrix matrix;
            private Vector2 screen;
            private int skin;
            private Hit pressed;
            private bool capturedLeft;
            internal bool Visible { get; private set; }
            internal bool Captured => Visible && (capturedLeft || window.OwnsPointer);

            internal NursePaymentPopup(CompanionWindow window) { this.window = window; }

            internal void Open(CompanionProfile target, Control anchor)
            {
                owner = target.OwnerId;
                profile = target.Id;
                epoch = target.DataEpoch;
                session = window.host.CreationSessionToken;
                activation = window.host.ActivationGeneration(target.Id);
                anchorRect = anchor.Rect;
                Visible = true;
                pressed = Hit.None;
            }

            private bool Matches(CompanionProfile current) => Visible && current != null && current.Id == profile &&
                current.OwnerId == owner && current.DataEpoch == epoch && window.host.CreationSessionToken == session &&
                window.host.ActivationGeneration(profile) == activation;

            internal void Close()
            {
                Visible = false;
                pressed = Hit.None;
                capturedLeft = false;
                panel = default(F5Rect);
                profile = owner = Guid.Empty;
            }

            internal void Prepare()
            {
                if (!Visible) return;
                if (!window.Visible || !window.ready || window.page != 1 || window.fishingPage ||
                    window.nursePaymentAnchor == null || !Matches(window.CurrentProfile()))
                {
                    Close();
                    return;
                }
                if (panel.Width > 0 && F5PopupPlacement.SameAnchor(anchorRect, window.nursePaymentAnchor.Rect) &&
                    matrix == window.matrix && screen == window.screen && skin == window.skin) return;
                pressed = Hit.None;
                anchorRect = window.nursePaymentAnchor.Rect;
                matrix = window.matrix;
                screen = window.screen;
                skin = window.skin;
                panel = F5PopupPlacement.Place(anchorRect, 270, 132, screen.X / matrix.M11, screen.Y / matrix.M22);
                title = new F5Rect(panel.X + 10, panel.Y + 5, panel.Width - 52, 30);
                close = new F5Rect(panel.Right - 34, panel.Y + 5, 26, 26);
                explanation = new F5Rect(panel.X + 10, panel.Y + 34, panel.Width - 20, 30);
                allow = new F5Rect(panel.X + 12, panel.Y + 72, 116, 34);
                deny = new F5Rect(panel.Right - 128, panel.Y + 72, 116, 34);
            }

            private Hit Target(Vector2 point)
            {
                if (close.Contains(point.X, point.Y)) return Hit.Close;
                if (allow.Contains(point.X, point.Y)) return Hit.Allow;
                if (deny.Contains(point.X, point.Y)) return Hit.Deny;
                return Hit.None;
            }

            internal bool Process(Vector2 point, bool left, bool right, int wheel)
            {
                if (!Visible) return false;
                Prepare();
                if (!Visible) return false;
                bool inside = panel.Contains(point.X, point.Y);
                bool newLeft = left && !window.previousLeft;
                bool escape = window.input.Hotkeys.IsNew((int)Microsoft.Xna.Framework.Input.Keys.Escape);
                if (!inside && !capturedLeft && !escape) return false;
                window.OwnsPointer = true;
                window.ConsumeWheel = wheel != 0;
                if (escape)
                {
                    window.input.ConsumeCancellation((int)Microsoft.Xna.Framework.Input.Keys.Escape);
                    Close();
                }
                else if (newLeft)
                {
                    capturedLeft = true;
                    pressed = Target(point);
                    window.ClaimAutoTeleportClick(left, right);
                }
                else if (capturedLeft && !left)
                {
                    Hit hit = pressed;
                    pressed = Hit.None;
                    capturedLeft = false;
                    if (hit == Target(point)) Execute(hit);
                }
                window.armedKey = null;
                window.hint.Hide();
                window.ReleaseTails(left, right, true);
                window.previousLeft = left;
                window.previousRight = right;
                return true;
            }

            private void Execute(Hit hit)
            {
                if (hit == Hit.Close) { Close(); return; }
                if (hit != Hit.Allow && hit != Hit.Deny || !Matches(window.CurrentProfile())) return;
                bool enabled = hit == Hit.Allow;
                window.Command(() => window.host.SetNursePlayerCoins(owner, profile, session, activation, epoch, enabled));
                window.contentInvalidated = true;
            }

            internal void Draw()
            {
                if (!Visible) return;
                bool? current = window.host.NursePlayerCoins(profile);
                var renderer = window.renderer;
                renderer.Pass(matrix, panel, () =>
                {
                    renderer.Panel(panel);
                    renderer.Text("玩家补护士差价", title, Color.White, .7f);
                    renderer.Text("AI先付钱币，余额不足时才使用玩家钱币补差。", explanation, Color.White, .6f);
                    renderer.Cross(close, true);
                    DrawButton("允许", allow, current == true, pressed == Hit.Allow);
                    DrawButton("不允许", deny, current == false, pressed == Hit.Deny);
                });
            }

            private void DrawButton(string text, F5Rect bounds, bool selected, bool down)
            {
                var element = new F5Element(F5ElementKind.Button, bounds, text, window.measure(text, .7f), .7f, F5Command.None);
                window.renderer.Button(element, false, selected, false,
                    bounds.Contains(window.pointer.X, window.pointer.Y), down);
            }
        }
    }
}
