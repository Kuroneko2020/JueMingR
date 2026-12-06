using System;
using System.Linq;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.F5;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Terraria
{
    internal static class MovementConfigurationChecks
    {
        internal static void Run()
        {
            var owner = new Controls(); var controls = new MovementControls(owner);
            var layout = new F5Layout { MovementAttached = true }; object font = new object();
            Func<string, F5Size> measure = text => new F5Size(text.Length * 14, 22);
            layout.Ensure(1280, 720, 1.5f, 11, font, measure);
            Require(layout.Elements.Count(e => e.Kind == F5ElementKind.Hotkey) == 4, "four row-end shared bindings");
            Require(layout.Elements.Count(e => e.Text == "智能防摔") == 1, "one standard rescue row");
            Require(!controls.ConfigurationExpanded && layout.Elements.Any(e => e.Command == F5Command.MovementFallConfigure), "the configuration button remains visible and the popup starts closed");
            controls.Execute(F5Command.MovementFallAllow0+1);var retained=owner.SmartFallProtection;
            layout.Ensure(1280,720,1.5f,11,font,measure);
            Require(owner.SmartFallProtection.Equals(retained),"opening the layout does not change saved permissions");
            controls.Execute(F5Command.MovementFallAllow0);
            controls.Execute(F5Command.MovementFallConfigure);
            int generation = layout.Generation; layout.Ensure(1280, 720, 1.5f, 11, font, measure);
            Require(controls.ConfigurationExpanded && layout.Generation == generation, "opening the anchored popup leaves the page layout and scroll extent unchanged");
            foreach (var element in layout.Elements)
                Require((int)element.Command < (int)F5Command.MovementFallAllow0 || (int)element.Command > (int)F5Command.MovementFallDeny12,
                    "permission buttons are owned by the popup rather than inserted into the movement page");
            var popup = new SmartFallConfigurationPopup(controls);
            Func<string, float, F5Size> popupMeasure = (text, scale) => new F5Size(text.Length * 12 * scale, 20 * scale);
            Matrix scaled = Matrix.CreateScale(1.5f);
            Vector2 fullScreen = new Vector2(1280, 720);
            var anchor = new F5Rect(140, 145, 88, 28);
            popup.Prepare(anchor, scaled, fullScreen, font, 1, popupMeasure);
            Require(popup.Maximum == 0 && popup.Panel.Bottom * scaled.M22 <= fullScreen.Y,
                "a full viewport presents all permissions inside the anchored popup");
            for (int i = 0; i < 13; i++)
                Require(popup.AllowButton(i).Width > 0 && popup.DenyButton(i).Width > 0 &&
                    popup.AllowButton(i).Y >= popup.View.Y && popup.DenyButton(i).Bottom <= popup.View.Bottom,
                    "each permission has an independent popup hit target inside its view");
            Action<F5Rect> click = rect =>
            {
                var point = new Vector2(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                popup.Process(true, default(KeyboardState), point, true, true, 0, scaled, fullScreen, font, 1, popupMeasure);
                popup.Process(true, default(KeyboardState), point, false, false, 0, scaled, fullScreen, font, 1, popupMeasure);
            };
            for (int i = 0; i < 13; i++)
            {
                Require(popup.IsAllowed(i), "default popup permission selection");
                click(popup.DenyButton(i));
                Require(!owner.SmartFallProtection.Allows(i) && !owner.IsEnabled(3), "popup permission changes without enabling main");
                click(popup.AllowButton(i));
                Require(owner.SmartFallProtection.Allows(i), "the same popup target restores its permission");
            }
            controls.Execute(F5Command.MovementFallOn); Require(owner.IsEnabled(3), "fourth main command targets rescue");
            Require(!owner.IsEnabled(0) && !owner.IsEnabled(1) && !owner.IsEnabled(2), "rescue does not enable neighbouring features");
            controls.Execute(F5Command.MovementFallOff);
            click(popup.CloseRect);
            layout.Ensure(1280, 720, 1.5f, 11, font, measure);
            Require(!popup.Visible && !layout.Elements.Any(e => e.Command == F5Command.MovementFallAllow0), "closing removes popup and page permission hit targets");
            controls.Execute(F5Command.MovementFallConfigure);
            Vector2 shortScreen = new Vector2(1280, 440);
            popup.Prepare(anchor, scaled, shortScreen, font, 1, popupMeasure);
            Require(popup.Maximum > 0 && popup.Panel.Bottom * scaled.M22 <= shortScreen.Y,
                "a short scaled viewport keeps the anchored popup on-screen and scrolls internally");
            var popupPoint = new Vector2(popup.View.X + popup.View.Width / 2, popup.View.Y + popup.View.Height / 2);
            for (int i = 0; i < popup.Maximum; i++)
                popup.Process(true, default(KeyboardState), popupPoint, false, false, -120, scaled,
                    shortScreen, font, 1, popupMeasure);
            Require(popup.Scroll == popup.Maximum && popup.AllowButton(12).Y < popup.View.Bottom,
                "internal scrolling reaches the final permission row");
            var denyLast = popup.DenyButton(12);
            var spiderweb = new Vector2(denyLast.X + denyLast.Width / 2, denyLast.Y + denyLast.Height / 2);
            popup.Process(true, default(KeyboardState), spiderweb, true, true, 0, scaled,
                shortScreen, font, 1, popupMeasure);
            popup.Process(true, default(KeyboardState), spiderweb, false, false, 0, scaled,
                shortScreen, font, 1, popupMeasure);
            Require(!owner.SmartFallProtection.Allows(12) && !owner.IsEnabled(3),
                "a scrolled popup click edits spiderweb permission without changing the main switch");
            var allowLast = popup.AllowButton(12);
            var staleRelease = new Vector2(allowLast.X + allowLast.Width / 2, allowLast.Y + allowLast.Height / 2);
            popup.Process(true, default(KeyboardState), staleRelease, true, true, 0, scaled,
                shortScreen, font, 1, popupMeasure);
            Vector2 changedScreen = new Vector2(1280, 360);
            popup.Process(true, default(KeyboardState), staleRelease, true, false, 0, Matrix.Identity,
                changedScreen, font, 1, popupMeasure);
            popup.Process(true, default(KeyboardState), staleRelease, false, false, 0, Matrix.Identity,
                changedScreen, font, 1, popupMeasure);
            Require(!owner.SmartFallProtection.Allows(12), "a scale or viewport change retires the old armed permission click");
            popup.Process(false, default(KeyboardState), staleRelease, false, false, 0, Matrix.Identity,
                changedScreen, font, 1, popupMeasure);
            Require(!popup.Visible && !popup.OwnsPointer, "losing the active presentation closes the popup and retires pointer ownership");
            Console.WriteLine("PASS movement layout: four rows, anchored-popup entry, stable page layout and thirteen independent permissions; CPU only");
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private sealed class Controls : IMovementControls
        {
            private MovementOptions options = new MovementOptions();
            public event Action DashModeChanged { add { } remove { } }
            public bool ControlsEnabled => true;
            public bool Available(int feature) => true;
            public bool IsEnabled(int feature) => options.Enabled(feature);
            public ContinuousDashMode DashMode => options.DashMode;
            public SmartFallProtectionOptions SmartFallProtection => options.SmartFallProtection;
            public bool SetEnabled(int feature, bool enabled) { options = options.WithEnabled(feature, enabled); return true; }
            public bool SetDashMode(ContinuousDashMode mode) { options = options.WithMode(mode); return true; }
            public bool SetSmartFallPermission(int capability, bool allowed) { options = options.WithSmartFallProtection(options.SmartFallProtection.WithPermission(capability, allowed)); return true; }
            public void TakeFeedback(Action<string> display) { }
        }
    }
}
