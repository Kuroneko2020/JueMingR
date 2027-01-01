using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using JueMingR.Features.Instruments;
using JueMingR.Features.Text;
using JueMingR.Infrastructure.Instruments;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameInput;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    // Isolated single-event inputs, never a recording. The selection dialog
    // and OS IME are outside this test. Worker, shell, page and input are real.
    internal static class NativeInstrumentPanelChecks
    {
        internal static void Run(object context) => Check(context, null, null);
        internal static void Visual(object context, ProbeGraphics graphics, string output) => Check(context, graphics, output);
        private static void Check(object context, ProbeGraphics graphics, string output)
        {
            var library = Get(context, "InstrumentLibrary");
            var shell = Get(context, "Shell"); var state = Get(shell, "State");
            var panel = Get(shell, "InstrumentUi"); var input = Get(context, "Input");
            var painter = Get(shell, "renderer");
            var player = Get(library, "Player");
            string root = Path.Combine(Terraria.Program.SavePath, "panel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var originalMouse = PlayerInput.MouseInfo;
            object owner = Main.CurrentInputTextTakerOverride;
            bool block = Main.blockInput, writing = PlayerInput.WritingText, inventory = Main.playerInventory;
            var entries = new List<string>();
            void Wait()
            {
                NativeQuickItemChecks.Until(() => { Call(library, "Poll"); return (bool)Get(library, "CanEdit"); });
            }
            object[] Parts() => ((IEnumerable)Get(panel, "parts")).Cast<object>().ToArray();
            object[] Commands(string kind) => Parts().Where(p => Get(p, "Action").ToString() == kind).ToArray();
            string Text() => string.Concat(Parts().Select(p => Get(Get(p, "Element"), "Text")));
            Vector2 At(object button)
            {
                var r = Get(Get(button, "Element"), "Rect");
                return new Vector2((float)Get(r, "X") + (float)Get(r, "Width") / 2,
                    (float)Get(r, "Y") + (float)Get(r, "Height") / 2);
            }
            void Frame(Vector2 point, bool down = false, int wheel = 0, string chars = "")
            {
                var raw = Vector2.Transform(point, Main.UIScaleMatrix);
                Call(input, "BeginUpdate"); Call(shell, "BeforeInput");
                PlayerInput.MouseInfo = new MouseState((int)(raw.X / PlayerInput.RawMouseScale.X),
                    (int)(raw.Y / PlayerInput.RawMouseScale.Y), 0, down ? ButtonState.Pressed : ButtonState.Released,
                    ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
                PlayerInput.ScrollWheelDelta = PlayerInput.ScrollWheelDeltaForUI = wheel;
                PlayerInput.Triggers.Reset();
                var tokens = down ? new List<string> { "Mouse1" } : new List<string>();
                Call(input, "AfterNativeMouse", tokens);
                Main.mouseLeft = PlayerInput.Triggers.Current.MouseLeft = tokens.Contains("Mouse1");
                PlayerInput.Triggers.Update(); Call(input, "AfterMapping");
                Main.keyState = chars.Contains("\r") ? new KeyboardState(Keys.Enter) : default;
                Call(input, "AfterKeyboardRefresh");
                Main.keyCount = chars.Length;
                for (int i = 0; i < chars.Length; i++) { Main.keyInt[i] = chars[i]; Main.keyString[i] = chars[i].ToString(); }
                Call(shell, "ProcessInput");
                Require(!(bool)Get(shell, "Failed"), "instrument panel consumes a native sample without failing the shell");
            }
            void Click(string action)
            {
                var part = Commands(action).First();
                Require((bool)Get(part, "Enabled"), action + " enabled for this entry");
                var at = At(part); Frame(at, true); Frame(at); Frame(Vector2.Zero);
            }
            void Picture(string name)
            {
                if (graphics == null) return;
                graphics.Image(Path.Combine(output, "instrument-" + name + ".png"), () =>
                {
                    Call(painter, "DrawInstrumentFrame", state); Call(panel, "Draw");
                }, Main.UIScaleMatrix, 960, 760);
            }
            try
            {
                Call(shell, "CloseAndSubmitPosition");
                Main.playerInventory = Main.LocalPlayer.mouseInterface = Main.blockInput = PlayerInput.WritingText = false;
                Main.CurrentInputTextTakerOverride = null;
                Call(library, "Open"); Wait();
                var worker = (InstrumentLibraryWorker)Get(library, "worker");
                for (int i = 0; i < 7; i++)
                {
                    byte[] fixture = (byte[])NativeInstrumentLibraryChecks.Sample.Clone();
                    fixture[25] = (byte)(80 + i);
                    string name = i == 6 ? new string('曲', 40) : "测试 " + (i + 1);
                    string path = Path.Combine(root, name + ".mid");
                    File.WriteAllBytes(path, fixture);
                    Call(library, "ImportSelected", new WindowsMidiFile(path)); Wait();
                    NativeQuickItemChecks.Until(() =>
                    {
                        Call(library, "Poll");
                        return worker.Current.Entries.Count > i && worker.Current.Entries[0].CanPlay;
                    });
                    entries.Add(worker.Current.Entries[0].Id);
                }
                if (graphics != null)
                {
                    Terraria.Localization.LanguageManager.Instance.SetLanguage("zh-Hans");
                    graphics.LoadItemTextures(worker.Current.Entries[0].Song.Versions.Select(v => v.ItemType));
                }
                Set(state, "Ready", true);
                Call(painter, "RefreshResources");
                Frame(Vector2.Zero); Frame(Vector2.Zero);
                Require((bool)Call(shell, "OpenInstrumentLibrary"), "open isolated library via shell");
                Call(painter, "Prepare", state, 960f, 760f, 1f);
                Frame(Vector2.Zero); Frame(Vector2.Zero);
                const string warning = "星星吉他和魔法竖琴会攻击并消耗魔力";
                var first = Commands("Play");
                Require(first.Length == 6 && At(first[1]).X > At(first[0]).X && At(first[2]).Y > At(first[0]).Y &&
                    Text().Contains(warning) && !Text().Contains("手持"), "double column six-card page exposes attack and mana before play");
                long builds = (long)Get(panel, "LayoutBuilds");
                int measures = (int)Get(Get(state, "Layout"), "MeasurementCount");
                for (int i = 0; i < 120; i++) Call(panel, "Prepare", Main.UIScaleMatrix, PlayerInput.OriginalScreenSize);
                Require(builds == (long)Get(panel, "LayoutBuilds") && measures == (int)Get(Get(state, "Layout"), "MeasurementCount"),
                    "steady library performs zero additional layouts and glyph measurements");
                Picture("library");
                Frame(At(first[0]), true); Frame(Vector2.Zero);
                Require(!(bool)Get(player, "Visible") && (bool)Get(panel, "Visible"), "dragging off play cannot start a song");
                Click("Next"); Require(Commands("Play").Length == 1, "last page has only the remaining entry");
                Click("Previous"); Click("Help");
                Require(Text().Contains(".midi") && Text().Contains("录音"), "local MIDI help explains supported input");
                Click("Back"); Click("Detail");
                Require(Parts().Count(p => (int)Get(p, "Item") > 0) == 8 && Text().Contains(warning) &&
                    !Text().Contains("手持") && !Text().Contains("时长已计入"), "detail shows all eight real versions without held-item decoration");
                Picture("versions");
                Click("Back"); Click("Delete");
                Require(Commands("Confirm").Length == 1 && worker.Current.Entries.Count == 7, "delete requires a separate confirmation");
                Click("Back");
                if (graphics == null)
                {
                    using (new NativeBlueprintInputContinuityChecks.ImeScope(Get(panel, "input")))
                    {
                        var rename = At(Commands("Rename").First());
                        Frame(rename, true); Frame(rename);
                        Require((bool)Get(panel, "OwnsTextToken"), "accepted rename release acquires the IME before another sample");
                        var editor = (TextEditBuffer)Get(panel, "Editor");
                        var composition = typeof(NativeBlueprintInputContinuityChecks).GetField("composition", BindingFlags.NonPublic | BindingFlags.Static);
                        composition.SetValue(null, "qu");
                        Frame(Vector2.Zero, chars: "\r");
                        Require((bool)Get(panel, "Editing") && !(bool)Get(library, "Saving"), "IME confirmation cannot also submit a rename");
                        composition.SetValue(null, "");
                        Frame(Vector2.Zero, chars: "曲库测试");
                        Require(editor.Text == "曲库测试", "the first committed name reaches the current native text lease");
                        Frame(Vector2.Zero); Click("Save"); Wait(); Frame(Vector2.Zero);
                        Require(worker.Current.Entries[0].Name == "曲库测试" && !(bool)Get(panel, "Editing"),
                            "only the confirmed matching renamed entry closes editing");
                    }
                }
                Main.playerInventory = true; Click("Play");
                Require((bool)Get(panel, "Visible") && Text().Contains("请先关闭背包") && !(bool)Get(player, "Visible"),
                    "blocked play explains the inventory restriction and leaves the library open");
                Main.playerInventory = false;
                Click("Play");
                Require(!(bool)Get(state, "Visible") && !(bool)Get(panel, "Visible") &&
                    (bool)Get(player, "Visible") && (string)Get(player, "SongId") == entries.Last(),
                    "accepted Play releases the library and F5 to the selected player session");
            }
            finally
            {
                Call(player, "Stop"); Call(shell, "CloseAndSubmitPosition");
                Main.CurrentInputTextTakerOverride = owner; Main.blockInput = block; PlayerInput.WritingText = writing;
                PlayerInput.MouseInfo = originalMouse; Main.playerInventory = inventory;
                foreach (var id in entries) if ((bool)Call(library, "Delete", id)) Wait();
            }
        }
    }
}
