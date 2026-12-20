using JueMingR.TerrariaHost.Companions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameInput;

namespace JueMingR.TerrariaHost.F5
{
    internal sealed partial class F5Shell
    {
        private CompanionZoneEditor zoneEditor;
        private readonly CompanionZoneToolbar zoneToolbar = new CompanionZoneToolbar();
        private readonly CompanionZoneOverlay zoneOverlay = new CompanionZoneOverlay();
        private CompanionZoneMap shownMap;
        private CompanionZoneEditor shownEditor;
        private long shownMapping;
        private Matrix shownZoom;
        private float shownGravity;
        internal void SuspendZoneDrawing()
        {
            shownMap = null; shownEditor = null;
            zoneEditor?.Suspend();
        }
        internal bool EditingZones => zoneEditor != null;
        internal bool ZonePointerOwned => EditingZones && ZoneInputAvailable;

        // The game-layer draw and the shared world-action gates must both
        // exist. Preserve suspended blueprint capture/projection contents.
        internal bool StartZoneEditor()
        {
            if (EditingZones || blueprint?.HasSession != true || !CanPresentNow || !inputState.CanStartActions ||
                blueprint.NativeUiBusy || Main.LocalPlayer.dead || Main.LocalPlayer.ghost) return false;
            var draft = CompanionZones.BeginEdit();
            if (draft == null) return false;
            CloseAndSubmitPosition();
            zoneEditor = new CompanionZoneEditor(draft);
            zoneEditor.Suspend();
            blueprint.Pointer.Cancel();
            blueprint.Toolbar.Cancel();
            blueprint.State.Interrupt();
            return true;
        }

        private void ExitZoneEditor()
        {
            SuspendZoneDrawing();
            zoneEditor = null;
            zoneToolbar.Dispose();
        }

        internal void RetireZones()
        {
            ExitZoneEditor();
            zoneOverlay.Dispose();
        }

        private bool ZoneInputAvailable => CanPresentNow && !inputState.NativeUiTransitionRequest &&
            blueprint?.HasSession == true && !blueprint.NativeUiBusy && !Main.LocalPlayer.dead && !Main.LocalPlayer.ghost;

        private void ProcessZoneInput()
        {
            var tool = zoneEditor;
            if (!tool.Draft.Valid || blueprint?.HasSession != true) { ExitZoneEditor(); return; }
            // Native modals retain their own pointer and Escape. Dropping the
            // drag here prevents an unobserved release committing on return.
            if (!ZoneInputAvailable) { tool.Suspend(); return; }
            // Consume even on the exit mapping. HostInputState owns the real
            // mouse tails before native mapping; BlueprintHooks additionally
            // covers held-item actions that bypass mapped click transitions.
            LeaseMouseInterface();
            ConsumeSample();
            if (!inputState.CanStartActions) { tool.Suspend(); return; }
            bool escape = inputState.Hotkeys.IsNew((int)Keys.Escape);
            if (escape) inputState.ConsumeCancellation((int)Keys.Escape);
            PlayerInput.Triggers.Current.Inventory = PlayerInput.Triggers.JustPressed.Inventory = false;
            if (CompanionZones.Saving) { tool.Suspend(); return; }
            // Process precedes Draw. Only the preceding presented draft can
            // authorize editing. A gap cancels its drag, not the draft or Esc.
            if (!zoneToolbar.Current || shownMapping + 1 != inputState.Mapping ||
                !ReferenceEquals(tool,shownEditor) || !ReferenceEquals(tool.Draft.Map,shownMap) ||
                shownZoom != Main.GameViewMatrix.ZoomMatrix || shownGravity != Main.LocalPlayer.gravDir)
            {
                tool.Suspend();
                if (escape && tool.Sample(CompanionZoneEditor.Gap, 0, 0, false, false, true)) ExitZoneEditor();
                return;
            }
            Vector2 raw = new Vector2(PlayerInput.MouseInfo.X, PlayerInput.MouseInfo.Y) * PlayerInput.RawMouseScale;
            Vector2 ui = Vector2.Transform(raw, Matrix.Invert(Main.UIScaleMatrix));
            int hit = zoneToolbar.Hit(ui);
            var zoom = Main.GameViewMatrix.ZoomMatrix;
            if (!(zoom.M11 > 0 && zoom.M22 > 0)) { tool.Suspend(); return; }
            var world = Vector2.Transform(raw, Matrix.Invert(zoom));
            if (Main.LocalPlayer.gravDir == -1) world.Y = Main.screenHeight - world.Y;
            world += Main.screenPosition;
            var map = tool.Draft.Map;
            if (hit == CompanionZoneEditor.World && !(world.X >= 0 && world.X < map.Width * 16 &&
                world.Y >= 0 && world.Y < map.Height * 16)) hit = CompanionZoneEditor.Gap;
            if (tool.Sample(hit, (int)(world.X / 16), (int)(world.Y / 16), inputState.RawMouseLeft,
                inputState.RawMouseRight, escape)) ExitZoneEditor();
        }

        private void DrawZoneToolbar()
        {
            if (zoneEditor == null || !zoneEditor.Draft.Valid || !ZoneInputAvailable) return;
            zoneToolbar.Draw(zoneEditor, State.Layout.DynamicTextSize);
        }

        internal void DrawZones(Platform.WorldTargets.WorldTargetView view)
        {
            shownMap = null; shownEditor = null;
            if (failed) return;
            var current = zoneEditor != null && zoneEditor.Draft.Valid && ZoneInputAvailable ? zoneEditor : null;
            zoneOverlay.Draw(current?.Draft.Map ?? CompanionZones.Current, view, current);
            if (current == null || !current.Draft.Map.Ready || view.Width <= 0 || view.Height <= 0) return;
            shownEditor = current; shownMap = current.Draft.Map; shownMapping = inputState.Mapping;
            shownZoom = Main.GameViewMatrix.ZoomMatrix; shownGravity = Main.LocalPlayer.gravDir;
        }
    }
}
