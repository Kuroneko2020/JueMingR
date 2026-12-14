using System;
using System.Collections.Generic;
using HarmonyLib;
using JueMingR.Platform.WorldTargets;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameInput;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCompanionZoneUiChecks
    {
        // Use the ordinary mapped mouse, Shell and actual worker. The pure
        // projection checks below cannot prove ownership or a reachable exit.
        internal static void FromConfiguration(object context, object window, ProbeGraphics graphics,
            string output, Action<string> click, Action rest)
        {
            var shell = Get(context, "Shell");
            var input = Get(context, "Input");
            var blueprint = Get(shell, "blueprint");
            var zones = shell.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionZones", true);
            object Live() => AccessTools.Property(zones, "Current").GetValue(null);
            int Value(object map, int x) => Convert.ToInt32(Call(map, "At", x, 24));
            var camera = Main.screenPosition;
            var owner = Main.LocalPlayer;
            int slot = owner.selectedItem;
            var original = owner.inventory[slot];
            try
            {
                Main.screenPosition = Vector2.Zero;
                owner.inventory[slot] = new Item();
                owner.inventory[slot].SetDefaults(Terraria.ID.ItemID.Gel);
                for (int round = 0; round < 2; round++)
                {
                    int x = 24 + round;
                    object before = Live();
                    click("zone-None/开始/");
                    rest();
                    Require((bool)Get(shell, "EditingZones") && !(bool)Get(window, "Visible") &&
                        (bool)Get(shell, "ZonePointerOwned") && !(bool)Get(blueprint, "ShowToolbar") &&
                        !(bool)Get(blueprint, "CanRetainWorldInput"),
                        "Start closes the independent companion window and takes priority over held gel");
                    graphics.Image(System.IO.Path.Combine(output, round == 0 ? "companion-zone-start.png" : "companion-zone-reopen.png"),
                        () => Call(shell, "DrawLayer"), Main.UIScaleMatrix, Main.screenWidth, Main.screenHeight);
                    var bar = Get(shell, "zoneToolbar");
                    var buttons = (Array)Get(bar, "buttons");
                    Require((bool)Get(bar, "Current"), "Shell draw presents a usable bottom toolbar");
                    var editor = Get(shell, "zoneEditor");
                    var draft = Get(editor, "Draft");
                    // The generic UiFrame simulates mapped controls. Here the
                    // editor must see the physical sample even when Mouse1 is
                    // removed *before* vanilla maps the action.
                    void Sample(Vector2 point, bool down)
                    {
                        Call(input, "BeginUpdate"); Call(shell, "BeforeInput");
                        NativeToolsUiChecks.Mouse(point, down);
                        var mouse = new List<string>();
                        if (down) mouse.Add("Mouse1");
                        Call(input, "AfterNativeMouse", mouse);
                        Require(mouse.Count == 0, "the active editor owns Mouse1 at mapping");
                        PlayerInput.Triggers.Reset();
                        PlayerInput.Triggers.Current.MouseLeft = mouse.Contains("Mouse1");
                        PlayerInput.Triggers.Update();
                        Main.mouseLeft = down; Main.mouseX = (int)point.X; Main.mouseY = (int)point.Y;
                        Call(input, "AfterMapping"); Call(input, "AfterKeyboardRefresh");
                        Call(shell, "ProcessInput"); Call(context, "UpdateRuntime"); Call(context, "UpdateShell");
                        Require(!(bool)Get(shell, "Failed"), "healthy editor frame");
                    }
                    void Press(Vector2 point)
                    {
                        Sample(point, false);
                        Sample(point, true);
                        PlayerInput.Triggers.Current.CopyInto(owner);
                        Require(!owner.controlUseItem && !owner.controlUseTile && !Main.mouseLeft,
                            "zone press never leaks to native world use");
                        Sample(point, false);
                    }
                    void Tool(int index) => Press(NativeToolsUiChecks.Point(Get(buttons.GetValue(index), "Rect")));
                    var tile = Vector2.Transform(new Vector2(x * 16 + 8, 24 * 16 + 8), Main.GameViewMatrix.ZoomMatrix);
                    Press(tile);
                    Require(!(bool)Get(draft, "CanUndo") && Value(Get(draft, "Map"), x) == 0,
                        "empty brush consumes the real click without changing a tile");
                    Tool(2); Press(tile);
                    Require(Value(Get(draft, "Map"), x) == 4 && Value(Live(), x) == 0,
                        "only the draft sees the released brush until confirmation");
                    Tool(round == 0 ? 8 : 9);
                    NativeQuickItemChecks.Until(() => { rest(); return !(bool)Get(shell, "EditingZones"); });
                    Require(Value(Live(), 24) == 4 && Value(Live(), 25) == 0 &&
                        ReferenceEquals(before, Live()) == (round == 1),
                        "successful confirmation publishes once, the next cancellation keeps the saved rule");
                    Call(shell, "OpenCompanions", Get(Get(Get(shell, "State"), "Layout"), "Viewport"));
                    rest(); rest();
                    Require((bool)Get(window, "Visible"), "the companion manager reopens after editing");
                    if ((int)Get(window, "page") != 1) click("configuration/");
                    if (Get(window, "pane").ToString() != "Action") click("configuration-action/");
                }
                Console.WriteLine("ZONE SHELL PASS Start, held gel, native input capture, commit, cancel and reopen");
            }
            finally { owner.inventory[slot] = original; Main.screenPosition = camera; }
        }

        internal static void Run(object context, object host, object profiles, Player human)
        {
            const int world = -1;
            var assembly = host.GetType().Assembly;
            Type TypeOf(string name) => assembly.GetType("JueMingR.TerrariaHost." + name, true);
            object New(string name, params object[] args) => Activator.CreateInstance(TypeOf(name),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public, null, args, null);
            object empty = AccessTools.Method(TypeOf("Companions.CompanionZoneMap"), "Empty").Invoke(null, new object[] { 8400, 2400 });
            var draft = New("Companions.CompanionZoneDraft", empty);
            var ui = New("F5.CompanionZoneEditor", draft);
            var overlay = New("F5.CompanionZoneOverlay");
            int At(int x, int y) => Convert.ToInt32(Call(Get(draft, "Map"), "At", x, y));
            bool Frame(int hit, int x, int y, bool down = false, bool right = false, bool escape = false) =>
                (bool)Call(ui, "Sample", hit, x, y, down, right, escape);
            void Click(int hit, int x = 0, int y = 0) { Frame(hit, x, y, true); Frame(hit, x, y); }
            int Project(int x, int y, bool edit = true) => (int)Call(overlay, "Project", Get(draft, "Map"),
                new WorldTargetView(x, y, 64, 32, 1), edit ? ui : null, false);

            Frame(world, 14, 12);
            Require((Rectangle)Get(ui, "Box") == new Rectangle(14, 12, 1, 1) && Convert.ToInt32(Get(ui, "Brush")) == 0,
                "empty brush starts with only a single tile frame");
            Click(world, 14, 12);
            Require(At(14, 12) == 0 && !Convert.ToBoolean(Get(draft, "CanUndo")), "empty brush never starts an undoable stroke");
            Click(0); Click(1); Click(2);
            Frame(3, 0, 0, true); Frame(world, 7, 8);
            Frame(world, 7, 8, true); Frame(5, 0, 0);
            Require(At(7, 8) == 0 && Get(ui, "Mode").ToString() == "Add", "no release crosses between toolbar and world");
            Frame(world, 7, 8, true); Frame(world, 4, 5, true);
            Require((Rectangle)Get(ui, "Box") == new Rectangle(4, 5, 4, 4) && At(4, 5) == 0 && Project(0, 0) == 4,
                "an inclusive reverse drag previews an unpublished, clipped triple pattern");
            Frame(world, 4, 5);
            Require(At(4, 5) == 7 && At(7, 8) == 7 && At(8, 8) == 0, "release paints just the closed box");
            Click(0); Click(2); Click(4); Click(world, 4, 5);
            Require(At(4, 5) == 5 && At(5, 5) == 7, "erase removes only selected interaction");
            Click(5); Click(world, 4, 5); Frame(world, 10, 11);
            Require((bool)Get(draft, "Holding") && At(4, 5) == 5 &&
                Convert.ToInt32(Call(draft, "PreviewAt", 10, 11, 10, 11)) == 5, "move previews the exact component");
            Require(!Frame(world, 10, 11, escape: true) && !(bool)Get(draft, "Holding") && At(4, 5) == 5,
                "Escape cancels only the held move");
            Frame(world, 4, 5);
            Click(world, 5, 6); Click(world, 0, 0);
            Require((bool)Get(draft, "Holding"), "invalid drop keeps the piece in hand");
            Click(world, 15, 16);
            Require(At(5, 6) == 0 && At(15, 16) == 7 && At(4, 5) == 5 && Get(ui, "Mode").ToString() == "Move",
                "moving is continuous and preserves nonmatching neighbours");
            Click(6); Click(world, 15, 16); Click(world, 4, 5);
            Require(At(15, 16) == 0 && At(4, 5) == 0, "continuous deletion");
            Click(7); Click(7);
            Require(At(4, 5) == 5 && At(15, 16) == 0, "undo goes back just one completed action");
            Click(3); Frame(world, 21, 23, true); Frame(world, 30, 30, true, true); Frame(world, 30, 30);
            Require(At(30, 30) == 0, "right click cancels the active paint gesture");
            Frame(world, 1, 1, true); Call(ui, "Suspend"); Frame(world, 40, 40);
            Require(At(2, 2) == 0, "losing focus or layout cancels an uncommitted drag");

            Click(0); Click(2); Frame(world, 100, 100, true); Frame(world, 8300, 2300);
            Frame(3, 0, 0);
            Require(Project(300, 300, false) == 0 && Project(0, 2301) == 0 && Project(300, 300) == 128,
                "hidden views do no work, visible projection scales with the viewport, not world area");
            object row = Get(overlay, "row");
            for (int i = 0; i < 120; i++)
                Require(Project(300 + i, 300) == 128, "translation keeps the same run budget");
            Require(ReferenceEquals(row, Get(overlay, "row")), "stable viewport reuses its sliding buffers");
            var period = AccessTools.Method(overlay.GetType(), "Period");
            int Scale(int x, int y) => (int)period.Invoke(null, new[] { Call(Get(draft, "Map"), "SizeAt", x, y) });
            Require(Scale(4, 5) < Scale(300, 300), "a tiny isolated island keeps a finer pattern than a world-scale rectangle");
            var pixels = (Color[])AccessTools.Method(overlay.GetType(), "Patterns").Invoke(null, null);
            int width = pixels.Length / (3 * 96);
            for (int band = 0; band < 3; band++)
            for (int slice = 0; slice < 3; slice++)
            {
                bool horizontal = false, vertical = false;
                int start = (band * 96 + 48) * width;
                for (int i = 0; i < 48; i++)
                for (int j = slice * 16; j < slice * 16 + 16; j++)
                {
                    horizontal |= pixels[start + j * width + i].A > 128;
                    vertical |= pixels[start + i * width + j].A > 128;
                }
                Require(horizontal && vertical, "even a one-tile strip shows each coarse pattern in any world phase");
            }
            Require(pixels[8 * width + 8].A > 0 &&
                pixels[96 * width + 7].A > 0 && pixels[192 * width + 8].A > 0 &&
                pixels[96 * width + width * 3 + 4].A > 0 && pixels[192 * width + width * 3 + 4].A == 0,
                "single-cell brush has gold dot and opposing diagonals");
            Require(Frame(world, 10, 10, escape: true) && Convert.ToInt32(Call(empty, "At", 300, 300)) == 0,
                "idle Escape discards the entire round and leaves the live source untouched");
            Console.WriteLine("PASS zone editor gestures, component moves, undo, focus, viewport clipping and stable buffers");
        }

        internal static void Draw(object window, ProbeGraphics graphics, string output)
        {
            var assembly = window.GetType().Assembly;
            Type TypeOf(string name) => assembly.GetType("JueMingR.TerrariaHost." + name, true);
            object New(string name, params object[] args) => Activator.CreateInstance(TypeOf(name),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public, null, args, null);
            object empty = AccessTools.Method(TypeOf("Companions.CompanionZoneMap"), "Empty").Invoke(null, new object[] { 120, 120 });
            var draft = New("Companions.CompanionZoneDraft", empty);
            var ui = New("F5.CompanionZoneEditor", draft);
            var overlay = New("F5.CompanionZoneOverlay");
            var bar = New("F5.CompanionZoneToolbar");
            var camera = Main.screenPosition;
            try
            {
                Main.screenPosition = Vector2.Zero;
                void Stroke(int action, int x = 0, int y = 0, int right = 0, int bottom = 0)
                {
                    Call(ui, "Sample", action, x, y, true, false, false);
                    Call(ui, "Sample", action, right, bottom, false, false, false);
                }
                Stroke(0); Stroke(-1, 5, 5, 71, 26);
                Stroke(1); Stroke(2); Stroke(-1, 8, 8, 21, 19); Stroke(-1, 35, 8, 68, 24);
                Stroke(-1, 26, 11, 26, 11); Stroke(-1, 9, 31, 62, 32);
                graphics.Image(System.IO.Path.Combine(output, "companion-zone-overlay.png"), () =>
                {
                    Call(overlay, "Draw", Get(draft, "Map"), new WorldTargetView(0, 0, 80, 50, 1), ui);
                    Call(bar, "Draw", ui, Get(window, "measure"));
                }, Matrix.Identity, 1280, 800);
                var buttons = (Array)Get(bar, "buttons");
                Require(buttons.Length == 10, "all ten tools are on the same bottom bar");
                for (int i = 0; i < buttons.Length; i++)
                    Require((int)Call(bar, "Hit", NativeToolsUiChecks.Point(Get(buttons.GetValue(i), "Rect"))) == i,
                        "actual toolbar layout and command hit share one rectangle");
            }
            finally
            {
                Main.screenPosition = camera;
                ((IDisposable)bar).Dispose();
                ((IDisposable)overlay).Dispose();
            }
        }
    }
}
