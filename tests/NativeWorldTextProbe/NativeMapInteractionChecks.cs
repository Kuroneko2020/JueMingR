using System;
using System.Reflection;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using Microsoft.Xna.Framework.Input;
using Terraria.GameInput;
using JueMingR.Features.Exploration;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Map;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeMapInteractionChecks
    {
        private sealed class TestIme : RealProxy
        {
            internal bool Candidates;
            internal TestIme(Type t) : base(t) { }
            public override IMessage Invoke(IMessage message)
            {
                var call = (IMethodCallMessage)message;
                object value = call.MethodName == "get_Composition" ? (object)"" : call.MethodName == "get_Candidates" ? (object)Candidates : null;
                return new ReturnMessage(value, null, 0, call.LogicalCallContext, call);
            }
        }

        internal static void DrawAndClick(ProbeGraphics graphics, string output, object context, object host, object frame)
        {
            var input = Get(context, "Input");
            var search = Get(host, "Search");
            var layer = Get(search, "Layer");
            var panel = Get(layer, "Panel");
            var selection = (MapSearchSelection)Get(search, "Selection");
            var text = Get(layer, "text");
            var ime = new TestIme(Get(text, "ime").GetType().GetInterfaces().Single(t => t.Name == "INotesIme"));
            Set(text, "ime", ime.GetTransparentProxy());
            Call(Get(context, "Shell"), "CloseForMapLocate");
            Set(input, "gameWindow", (Func<IntPtr>)(() => new IntPtr(1)));
            Set(input, "foregroundWindow", (Func<IntPtr>)(() => new IntPtr(1)));
            PlayerInput.Triggers.Initialize();
            FocusHelper.IsSelectedApplication = true;
            typeof(PlayerInput).GetField("RawMouseScale", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).SetValue(null, Vector2.One);
            Main.blockInput = PlayerInput.WritingText = false;
            Main.mapEnabled = Main.mapFullscreen = true;
            MapHelper.Initialize();
            var ore = new MapTile { Type = MapHelper.tileLookup[211], Light = 255 };
            Main.Map.SetTile(530, 200, ref ore);
            Main.Map.SetTile(640, 280, ref ore);
            Main.Map.SetTile(720, 185, ref ore);
            Call(host, "SetSearch", true);

            List<string> Sample(int x, int y, bool left, Keys key = Keys.None, string chars = null)
            {
                PlayerInput.Triggers.Reset();
                Call(input, "BeginUpdate");
                Call(context, "BeforeSearchInput");
                Call(Get(context, "Shell"), "BeforeInput");
                PlayerInput.MouseX = x; PlayerInput.MouseY = y;
                PlayerInput.MouseInfo = new MouseState(x, y, 0, left ? ButtonState.Pressed : ButtonState.Released,
                    ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
                var sources = new List<string> { "Mouse1", "Mouse2" };
                Call(input, "AfterNativeMouse", sources);
                Call(input, "AfterMapping");
                if (chars != null)
                {
                    Main.keyCount = 1;
                    Main.keyInt[0] = chars[0];
                    Main.keyString[0] = chars;
                }
                Main.keyState = key == Keys.None ? default(KeyboardState) : new KeyboardState(key);
                Call(input, "AfterKeyboardRefresh");
                Call(context, "DispatchInput");
                return sources;
            }
            void Draw()
            {
                Call(layer, "Begin");
                Call(layer, "Draw", frame);
                Call(layer, "Completed", frame);
                Require(GetOptional(layer, "visible") != null, "production draw published map search hit geometry");
            }
            Sample(0, 0, false);
            Sample(0, 0, false);
            graphics.Image(Path.Combine(output, "map-search-empty.png"), Draw, Matrix.Identity);
            Require(!Sample(44, 65, true).Contains("Mouse1"), "panel owns the original mouse source");
            Sample(44, 65, false);
            Require((bool)Get(text, "Owned"), "field claims text on release");
            ime.Candidates = true;
            Sample(44, 65, false, Keys.Enter, "\r");
            Require((bool)Get(text, "Owned") && !(bool)Get(search, "Searching"), "IME owns first Enter");
            ime.Candidates = false;
            Sample(44, 65, false);
            Sample(44, 65, false, Keys.None, Lang.GetItemNameValue(947));
            Sample(44, 65, false, Keys.Enter, "\r");
            Require(!(bool)Get(text, "Owned") && !Main.blockInput && (bool)Get(search, "Searching"), "fresh Enter submits and releases lease");
            Sample(44, 65, false);
            Until(() => { Call(search, "Update"); return !(bool)Get(search, "Searching"); });
            Require(selection.Matches.Count == 3, "native text to three map markers");
            graphics.Image(Path.Combine(output, "map-search-three.png"), Draw, Matrix.Identity);
            int layouts = (int)Get(panel, "FieldLayouts") + (int)Get(panel, "ButtonLayouts");
            graphics.Pixels(Draw, Matrix.Identity);
            Require(layouts == (int)Get(panel, "FieldLayouts") + (int)Get(panel, "ButtonLayouts"), "stable field and buttons reuse layout");
            var filtered = Sample(640, 280, true);
            Require(!filtered.Contains("Mouse1") && filtered.Contains("Mouse2") && !(bool)Get(input, "MapPointerOwned"),
                "search frame leaves right mouse and wheel available");
            Sample(640, 280, false);
            Require(selection.Selected.X == 640.5f, "visible frame click selects same instance");
            graphics.Image(Path.Combine(output, "map-search-selected.png"), Draw, Matrix.Identity);
            Sample(366, 65, true);
            Sample(366, 65, false);
            Require(!Main.mapFullscreen && selection.Tracking.Count == 1 && selection.Tracking[0].Target.X == 640.5f,
                "track button closes fullscreen and keeps exactly selected location");
            Call(search, "Update");
            Main.screenPosition = Main.LocalPlayer.Center - new Vector2(480, 320);
            graphics.Image(Path.Combine(output, "map-track-edge.png"), () => Call(Get(search, "World"), "Draw", search, null), Main.GameViewMatrix.ZoomMatrix);
            Main.screenPosition = new Vector2(640.5f * 16 - 480, 280.5f * 16 - 320);
            graphics.Image(Path.Combine(output, "map-track-world.png"), () => Call(Get(search, "World"), "Draw", search, null), Main.GameViewMatrix.ZoomMatrix);
            Main.mapFullscreen = true;
            graphics.Image(Path.Combine(output, "map-search-tracked.png"), Draw, Matrix.Identity);
            Sample(355, 100, true);
            Sample(355, 100, false);
            Require(selection.Tracking.Count == 0, "reopen and stop without a hidden candidate");
            Console.WriteLine("PASS: production map bar, IME precedence, native mouse filter, frame selection and management.");
        }

        private static void Until(Func<bool> step)
        {
            for (int i = 0; i < 100; i++) if (step()) return;
            throw new InvalidOperationException("small-map search did not finish");
        }

        internal static void Run(object context, object host)
        {
            var search = Get(host, "Search");
            var selection = (MapSearchSelection)Get(search, "Selection");
            var binding = (JueMingR.Platform.Hotkeys.HotkeyBindings)Get(Get(Get(context, "Shell"), "hotkeys"), "Bindings");
            Require(!(bool)Get(host, "SearchEnabled") && binding.Get("map-search.toggle") == null, "search starts off and unbound");
            Main.mapFullscreen = false;
            Main.mapEnabled = true;
            Set(search, "CloseBrowser", (Action)(() => Call(Get(context, "Shell"), "CloseForMapLocate")));
            Require(!(bool)Call(search, "FromItem", 1) && !Main.mapFullscreen, "unmapped item preserves manual control");
            var ore = new MapTile { Type = MapHelper.tileLookup[211], Light = 255 };
            foreach (int x in new[] { 26, 130, 160, 196 }) Main.Map.SetTile(x, 50, ref ore);
            Require((bool)Call(search, "FromItem", 947) && Main.mapFullscreen && !(bool)Get(host, "SearchEnabled"), "temporary item request");
            Main.mapFullscreen = false;
            Call(search, "Update");
            Require(!(bool)Get(search, "Bar") && !(bool)Get(search, "Searching"), "temporary close cancels pending work");
            Require((bool)Call(search, "FromItem", 947), "immediate retry");
            Until(() => { Call(search, "Update"); return !(bool)Get(search, "Searching"); });
            Require(selection.Matches.Count == 3 && selection.Selected.X == 130.5f && Main.mapFullscreenPos.X == 130.5f,
                "ID search focuses nearest once");
            var second = selection.Matches[1];
            Call(search, "Focus", second, true);
            Require(Main.mapFullscreenPos.X == 160.5f, "choose second");
            Main.mapFullscreenPos = new Vector2(42, 60);
            Call(search, "Update");
            Require(Main.mapFullscreenPos.X == 42, "manual pan survives");
            Call(search, "Track");
            Require(!Main.mapFullscreen && selection.Tracking.Count == 1 && selection.Tracking[0].Target == second &&
                selection.Matches.Count == 0 && !(bool)Get(search, "Bar") && (bool)Get(search, "Showing"), "management survives temporary close");
            Main.mapFullscreen = true;
            Call(host, "SetSearch", true);
            Call(search, "Submit", "Chlorophyte");
            Call(search, "Focus", second, false);
            Require((bool)Get(search, "Searching") && (string)Get(search, "Message") == "正在搜索…" &&
                Main.mapFullscreenPos.X == 160.5f, "centering a track preserves independent query progress");
            foreach (int x in new[] { 130, 26 })
            {
                Call(search, "Submit", "Chlorophyte");
                Until(() => { Call(search, "Update"); return !(bool)Get(search, "Searching"); });
                foreach (var target in selection.Matches)
                    if (target.X == x + .5f) selection.Select(target);
                Call(search, "Track");
                Main.mapFullscreen = true;
            }
            Require(selection.Tracking.Count == 3, "three independent tracks");
            var fourth = new MapSearchTarget("石块", 1, new[] { new MapSearchCell(27, 27) });
            Call(search, "Submit", "Chlorophyte");
            Until(() => { Call(search, "Update"); return !(bool)Get(search, "Searching"); });
            selection.Publish(new[] { fourth });
            Call(search, "Track");
            Require((string)Get(search, "Message") == "最多同时追踪3个目标，请先停止一项追踪。" && Main.mapFullscreen &&
                selection.Tracking.Count == 3 && selection.Selected == fourth, "capacity refusal leaves selection");
            Call(search, "Stop", selection.Tracking[2]);
            Require(GetOptional(search, "Message") == null && selection.Selected == fourth, "a newly free slot clears only capacity feedback");
            Call(search, "Track");
            Main.mapFullscreen = true;
            Call(search, "Submit", "Chlorophyte");
            Call(search, "CancelResults");
            Call(search, "Update");
            Require(selection.Matches.Count == 0 && selection.Tracking.Count == 3, "cancel isolates tracks");
            Call(search, "Submit", "no-such-ore-243");
            Until(() => { Call(search, "Update"); return !(bool)Get(search, "Searching"); });
            Call(search, "Focus", second, false);
            Call(search, "Stop", selection.Tracking[1]);
            Require((string)Get(search, "Message") == "已探索区域中未找到该目标" && selection.Tracking.Count == 2,
                "centering and stopping active tracks preserve a separate no-match result");
            Call(host, "SetSearch", false);
            Require((bool)Get(search, "Showing") && !(bool)Get(search, "Bar"), "switch-off keeps independent management");
            while (selection.Tracking.Count > 0) Call(search, "Stop", selection.Tracking[0]);
            Require(!(bool)Get(search, "Showing"), "last stop returns to ordinary map");
            var world = Get(search, "World");
            var place = world.GetType().GetMethod("Place", BindingFlags.NonPublic | BindingFlags.Static);
            var used = new Rectangle[] { new Rectangle(640, 200, 148, 80), Rectangle.Empty, Rectangle.Empty, Rectangle.Empty };
            for (int i = 1; i <= 3; i++)
            {
                used[i] = (Rectangle)place.Invoke(null, new object[] { Vector2.UnitX, 800, 480, 164, 48, used, i });
                for (int j = 0; j < i; j++) Require(!used[i].Intersects(used[j]), "simultaneous guidance avoids earlier rows");
            }
            foreach (int x in new[] { 26, 130, 160, 196 })
            {
                var blank = new MapTile();
                Main.Map.SetTile(x, 50, ref blank);
            }
            Console.WriteLine("PASS: map search handoff, cancellation, tracking, pan, capacity, and merchant coexistence.");
        }
    }
}
