using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using JueMingR.Features.ItemBrowser;
using JueMingR.Features.Notes;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeBrowserVisualChecks
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal static void Run(ProbeGraphics graphics, string output)
        {
            Directory.CreateDirectory(output);
            NativeAnnouncementIconChecks.Draw(graphics, output);
            var assembly = Assembly.LoadFrom(Path.Combine(Program.Repository, "artifacts/build/Debug/work/bin/JueMingR.TerrariaHost/x86/Debug/net472/JueMingR.TerrariaHost.dll"));
            object host = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.ItemBrowser.HostItemKnowledge"), Flags, null, new object[] { null }, null);
            long catalogMapping=0;Call(Get(host,"Native"),"BindPlacementClock",(Func<long>)(()=>catalogMapping));
            object shell = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.F5.F5Interaction"), true);
            object input = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.Input.HostInputState"), true);
            object renderer = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.F5.F5Renderer"), true);
            object page = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.ItemBrowser.BrowserPresentation"), Flags, null, new[] { host, shell, input, null }, null);
            try
            {
                Main.gameMenu = Main.hideUI = false; Set(shell, "Ready", true); Call(shell, "Navigate", 3); Call(shell, "RestoreVisible");
                Call(renderer, "RefreshResources");
                var state = Get(host, "Workspace"); Call(state, "Navigate", 172, false);
                Action<int, int, float, string> draw = (width, height, scale, name) =>
                {
                    Matrix transform = Matrix.CreateScale(scale);
                    Call(renderer, "Prepare", shell, (float)width, (float)height, scale);
                    // First build computes visible IDs without calling LoadItem;
                    // original XNBs are then loaded into the native Asset slots.
                    Set(page, "View", Get(Get(shell, "Layout"), "Viewport")); Set(page, "row", 30f);
                    object directory = GetOptional(Get(host, "Native"), "Catalog");
                    Set(page, "matches", directory == null ? new int[0] : Call(directory, "Search", (string)Get(state, "Query"), 0, false));
                    Set(page, "shownStatus", Get(Get(host, "Native"), "Status")); Set(page, "shownLocatorStatus", "附近箱内定位"); Call(page, "Build");
                    graphics.LoadItemTextures(((IEnumerable)Get(page, "Parts")).Cast<object>().Select(p => (int)Get(p, "Type")).Where(i => i > 0).Distinct());
                    Set(page, "dirty", true); Call(page, "Prepare", true, transform);
                    graphics.Image(Path.Combine(output, name), () => { Call(renderer, "Draw", shell, transform, false, false); Call(page, "Draw"); }, transform, width, height);
                    long layouts = (long)Get(page, "LayoutBuilds"), searches = (long)Get(page, "Searches"); object icons = Get(page, "renderer");
                    long loads = (long)Get(icons, "IconLoads"), sets = (long)Get(icons, "VisibleSetBuilds");
                    if ((bool)Get(Get(host, "Native"), "Ready"))
                    {
                        for (int i = 0; i < 120; i++) Call(page, "Prepare", true, transform);
                        Require((long)Get(page, "LayoutBuilds") == layouts && (long)Get(page, "Searches") == searches && (long)Get(icons, "IconLoads") == loads && (long)Get(icons, "VisibleSetBuilds") == sets, "steady visible browser does no layout/search/icon-set/texture rebuild");
                    }
                };
                draw(960, 760, 1, "browser-loading.png");
                for (int i = 0; i < 1800; i++) { catalogMapping++;Call(host, "Step", true); }
                Require((bool)Get(Get(host, "Native"), "Ready"), "visual native catalog ready");
                Call(state, "Navigate", 4956, false);
                CheckRecipePin(graphics, output, assembly, host, shell, input, renderer, page, draw);
                Call(state, "Navigate", 172, false);
                draw(960, 760, 1, "browser-two-panes.png"); draw(960, 580, 1, "browser-compact-detail.png");
                draw(1280, 720, 1.5f, "browser-720p-150-detail.png");
                Set(state, "Group", 0); draw(1280, 720, 1.5f, "browser-720p-150-alternatives.png"); Set(state, "Group", -1);
                Set(state, "Detail", false); draw(1280, 720, 1.5f, "browser-720p-150-catalog.png");
                draw(960, 400, 1, "browser-too-short.png");
                Set(state, "Query", "no-such-item-987654321"); Call(Get(page, "query"), "Insert", "no-such-item-987654321");
                draw(960, 760, 1, "browser-no-match.png");
                Set(state, "Query", ""); Call(Get(page, "query"), "SelectAll"); Call(Get(page, "query"), "DeleteSelection"); Set(state, "CatalogOffset", 6150);
                draw(960, 760, 1, "browser-last-page.png");
                var recipe = NativeBrowserUiChecks.LongRelation(Get(host, "Native")); Call(state, "Navigate", recipe.Output, false); Set(state, "Kind", 0);
                var choices = ((IEnumerable)Call(Get(host, "Sources"), "Find", recipe.Output, false, 0, Get(host, "Native"), Get(host, "Shops"))).Cast<object>().ToArray();
                Set(state, "RelationOffset", Array.FindIndex(choices, r => (string)Get(r, "Id") == recipe.Id)); Set(state, "DetailScroll", 2);
                draw(960, 860, 1, "browser-long-relation.png");
                Set(state, "DetailScroll", 3); draw(1280, 720, 1.5f, "browser-long-relation-150.png");
                Call(state, "Navigate", 9, true); Call(state, "Back"); Call(page, "CancelEdit");
                Require((int)Get(state, "Selected") == recipe.Output, "return and editor cancel preserve long relation history");
                draw(960, 760, 1, "browser-return-cancel.png");
                NativeBrowserLocatorVisualChecks.Run(graphics, output, assembly, host, page, draw);
                NativeBrowserLifecycleChecks.Run(graphics, output, assembly);
                Console.WriteLine("PASS: original XNB browser drawings produced; inspect each PNG before delivery.");
            }
            finally { ((IDisposable)page).Dispose(); ((IDisposable)host).Dispose(); }
        }

        private static void CheckRecipePin(ProbeGraphics graphics, string output, Assembly assembly, object host,
            object shell, object input, object renderer, object page, Action<int, int, float, string> draw)
        {
            string root = Path.Combine(output, "recipe-reopen-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var catalog = (BrowserCatalog)Get(Get(host, "Native"), "Catalog");
            var originalMouse = PlayerInput.MouseInfo;
            var previousLeave = GetOptional(shell, "BeforeLeave");
            var screen = new Vector2(960, 860);
            string id = null;
            try
            {
                foreach (bool reopening in new[] { false, true })
                {
                    var owner = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.Notes.HostNotes"),
                        Flags, null, new object[] { root }, null);
                    var workspace = (NotesWorkspace)Get(owner, "Workspace");
                    var notes = Activator.CreateInstance(assembly.GetType("JueMingR.TerrariaHost.Notes.NotesPresentation"),
                        Flags, null, new object[] { workspace }, null);
                    try
                    {
                        var feature = workspace.Feature;
                        NativeQuickItemChecks.Until(() => { Call(owner, "Update"); return feature.Loaded; });
                        Require(feature.Readable, "isolated notes file loads: " + feature.Error);
                        Call(notes, "Attach", shell);
                        Call(notes, "Prepare", true, Matrix.Identity, screen);
                        object pins = Get(notes, "pins");
                        if (!reopening)
                        {
                            object[] leftSide = { new Vector2(365, 30), new Vector2(969, 30), screen, null };
                            object[] edge = { new Vector2(5, 830), new Vector2(950, 830), screen, null };
                            Require((bool)Call(pins, "TryPlaceNew", leftSide) && (float)Get(leftSide[3], "Right") <= 365 &&
                                (bool)Call(pins, "TryPlaceNew", edge) && (float)Get(edge[3], "Bottom") <= screen.Y &&
                                (float)Get(edge[3], "Right") <= screen.X, "measured note tries the left side before clamping to the viewport");
                            Set(page, "PinRecipe", (Action<string, string, Action<string>>)((title, body, reply) =>
                                Call(notes, "PinRecipe", title, body, reply)));
                            draw(960, 860, 1, "browser-zenith-pin.png");
                            object button = ((IEnumerable)Get(page, "Parts")).Cast<object>().Single(p => (int)Get(p, "Command") == 29);
                            Vector2 point = NativeToolsUiChecks.Point(Get(Get(button, "Element"), "Rect"));
                            foreach (string key in new[] { "mapped", "nativePermission", "IsFocused", "finalized" }) Set(input, key, true);
                            void Sample(Vector2 at, bool left)
                            {
                                NativeToolsUiChecks.Mouse(at, left);
                                Call(page, "Process", true, at, false, true);
                            }
                            Sample(point, false); Sample(point, true); Sample(Vector2.Zero, true); Sample(point, false);
                            Require(!feature.Busy && feature.Saved.Notes.Count == 0, "a drag out and back cancels recipe creation");
                            Sample(point, true); Sample(point, false);
                            Require(feature.Busy && feature.Saved.Notes.Count == 0 && (bool)Get(page, "ConsumeLeft"),
                                "one physical release starts a real save with no premature pin: " + GetOptional(page,"recipeNotice"));
                            NativeQuickItemChecks.Until(() => { Call(owner, "Update"); return !feature.Busy; });
                            Require((string)Get(page, "recipeNotice") == "已悬挂配方笔记。" &&
                                File.Exists(Path.Combine(root, "JueMingRData", "notes", "notes.json")), "successful receipt follows file commit");
                            int refusals = 0; string reason = null;
                            Call(notes, "PinRecipe", new string('名', 81), "木材 ×3", (Action<string>)(e => { reason = e; refusals++; }));
                            Require(refusals == 1 && reason == "配方标题或材料内容超出笔记限制。" && workspace.Error == null && !feature.Busy,
                                "recipe refusal must reach the browser once without flagging the saved pin");
                            Call(notes, "Prepare", true, Matrix.Identity, screen);
                            Call(page, "Prepare", true, Matrix.Identity);
                            graphics.Image(Path.Combine(output, "browser-zenith-pin-saved.png"), () =>
                            {
                                Call(notes, "DrawPins"); Call(renderer, "Draw", shell, Matrix.Identity, false, false); Call(page, "Draw");
                            }, Matrix.Identity, (int)screen.X, (int)screen.Y);
                            draw(1280, 720, 1.5f, "browser-zenith-pin-150.png");
                        }
                        var note = feature.Saved.Notes.Single();
                        int[] ids = { 757, 3063, 3065, 2880, 1826, 3018, 65, 1123, 989, 3507 };
                        Require((!reopening || note.Id == id) && note.Pinned && note.Title == catalog.Find(4956).Name + "的配方" &&
                            note.Body.Split('\n').SequenceEqual(ids.Select(i => catalog.Find(i).Name + " ×1")), "saved Zenith pin retains all ten localized slots");
                        id = note.Id;
                        var pin = ((IEnumerable)Get(pins, "Pins")).Cast<object>().Single();
                        var rect = Get(pin, "Rect");
                        Require(ReferenceEquals(Get(pin, "Note"), note) && (float)Get(rect, "X") >= 0 && (float)Get(rect, "Y") >= 0 &&
                            (float)Get(rect, "Right") <= screen.X && (float)Get(rect, "Bottom") <= screen.Y, "receipt and reload both show the saved pin within the viewport");
                        if (reopening)
                        {
                            Call(pins, "Pointer", (float)Get(rect, "X") + 9, (float)Get(rect, "Y") + 60, false, false,
                                -1200, true, true, false, screen.X, screen.Y, false, false, false);
                            Require((float)Get(pin, "Scroll") > 0, "the remaining material slots can be read after reopening");
                            graphics.Image(Path.Combine(output, "browser-zenith-pin-reopened.png"),
                                () => Call(notes, "DrawPins"), Matrix.Identity, (int)screen.X, (int)screen.Y);
                        }
                    }
                    finally { Call(notes, "FailClosed"); Call(owner, "OnExit", null, EventArgs.Empty); }
                }
                Console.WriteLine("PASS physical recipe click, saved ten-slot Zenith pin and fresh Notes owner reload.");
            }
            finally { PlayerInput.MouseInfo = originalMouse; Set(page, "PinRecipe", null); Set(shell, "BeforeLeave", previousLeave); }
        }
    }
}
