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
    // Isolated test pulses, never a recording. The selection dialog
    // and OS IME are outside this test. Worker, shell, page and input are real.
    internal static class NativeInstrumentPanelChecks
    {
        internal static void Run(object context) => Check(context, null, null);
        internal static void Visual(object context, ProbeGraphics graphics, string output) => Check(context, graphics, output);

        // Five identical pulses in just under a second. Slower versions cross
        // the whole-second display boundary, unlike the original single event.
        private static byte[] Pulses()
        {
            var data = new List<byte>(NativeInstrumentLibraryChecks.Sample.Take(22));
            data[21] = 44;
            for (int i = 0; i < 5; i++) data.AddRange(new byte[] { 0, 144, 60, 80, 36, 128, 60, 0 });
            data.AddRange(new byte[] { 0, 255, 47, 0 });
            return data.ToArray();
        }

        // An artificial up/down scan, then a held key. Eight half-second
        // steps and one four-second hold fit every pitched item at source speed.
        private static byte[] SoloScan()
        {
            var data = new List<byte>(NativeInstrumentLibraryChecks.Sample.Take(22));
            for (int i = 0; i <= 8; i++)
            {
                byte key = (byte)(60 + 2 * Math.Min(i, 8 - i));
                data.AddRange(new byte[] { 0, 144, key, 80 });
                if (i == 8) data.AddRange(new byte[] { 0x86, 0 }); // 768 ticks at 96 PPQ
                else data.Add(96);
                data.AddRange(new byte[] { 128, key, 0 });
            }
            data.AddRange(new byte[] { 0, 255, 47, 0 });
            data[21] = (byte)(data.Count - 22);
            return data.ToArray();
        }

        private static string[] DetailRow(object[] parts, int type)
        {
            int icon = Array.FindIndex(parts, p => (int)Get(p, "Item") == type);
            Require(icon >= 0, "the version has its own item icon");
            return parts.Skip(icon + 1).Select(p => Get(p, "Element"))
                .TakeWhile(e => Get(e, "Kind").ToString() == "Text").Select(e => (string)Get(e, "Text")).ToArray();
        }

        private static void CheckVersions(object[] parts, InstrumentSong song)
        {
            string Time(long us)
            {
                var span = TimeSpan.FromSeconds(Math.Ceiling(us / 1e6));
                return string.Format("{0:00}:{1:00}", (int)span.TotalMinutes, span.Seconds);
            }
            Require(song.Versions.Any(v => v.Playable && v.Adapted && Time(v.DurationUs) != Time(song.DurationUs)) &&
                song.Versions.Any(v => !v.Playable), "pulse fixture distinguishes original, adapted and unavailable times");
            Require(parts.Any(p => ((string)Get(Get(p, "Element"), "Text")).Contains("原曲 " + Time(song.DurationUs))),
                "the detail heading retains the source duration");
            foreach (var version in song.Versions)
            {
                var row = DetailRow(parts, version.ItemType);
                // These monophonic pulses have neither harmony nor a percussion track.
                bool chord = version.ItemType == 4057 || version.ItemType == 4372 || version.ItemType == 4715;
                bool drum = version.ItemType == 4673;
                string voice = chord ? "和弦" : drum ? "鼓点" : "旋律";
                Require(version.Playable == (!chord && !drum) && version.Reason.Contains(voice),
                    "the pulse result distinguishes melody from absent backing and drums " + version.ItemType);
                string grade = !version.Playable ? "不适合" : version.Adapted ? "已改编" : "适合";
                Require(row.Length >= 4 && row[1] == grade && string.Concat(row.Skip(2).Take(row.Length - 3)) == version.Reason &&
                    row.Last() == (version.Playable ? Time(version.DurationUs) : "—"),
                    "each icon retains its grade, complete wrapped reason and own duration " + version.ItemType);
            }
        }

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
            int oldWidth = Main.screenWidth, oldHeight = Main.screenHeight;
            var oldScreen = PlayerInput.OriginalScreenSize; var oldMatrix = Main.UIScaleMatrix;
            float oldScale = Main.UIScale;
            int oldWheel = PlayerInput.ScrollWheelDelta, oldUiWheel = PlayerInput.ScrollWheelDeltaForUI;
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
            void Viewport(int width, int height, float scale)
            {
                Main.screenWidth = width; Main.screenHeight = height; PlayerInput.CacheOriginalScreenDimensions();
                NativeBlueprintUiChecks.SetScale(scale);
                Call(painter, "Prepare", state, (float)width, (float)height, scale);
                Frame(Vector2.Zero);
            }
            void Picture(string name, int width = 960, int height = 760)
            {
                if (graphics == null) return;
                graphics.Image(Path.Combine(output, "instrument-" + name + ".png"), () =>
                {
                    Call(painter, "DrawInstrumentFrame", state); Call(panel, "Draw");
                }, Main.UIScaleMatrix, width, height);
            }
            void ScrollToButton(string action, string picture, int width, int height)
            {
                var frame = Get(panel, "frame");
                var point = new Vector2((float)Get(frame, "X") + 20, (float)Get(frame, "Y") + 30);
                var button = Commands(action).Single();
                long before = (long)Get(panel, "LayoutBuilds");
                int measures = (int)Get(Get(state, "Layout"), "MeasurementCount");
                float max = (float)Get(panel, "maxScroll");
                Require(max > 0 && (float)Get(panel, "scroll") == 0 && (bool)Get(button, "Enabled"),
                    "short viewport starts above a reachable " + action);
                void Wheel(int delta)
                {
                    Frame(point, wheel: delta);
                    Require((bool)Get(panel, "ConsumeWheel") && PlayerInput.ScrollWheelDelta == 0 && PlayerInput.ScrollWheelDeltaForUI == 0,
                        "the library owns the wheel even at the ends");
                }
                int steps = (int)Math.Ceiling(max / 48) + 1;
                for (int i = 0; i < steps; i++) Wheel(-120);
                var rect = Get(Get(button, "Element"), "Rect");
                Require((float)Get(panel, "scroll") == max && (float)Get(rect, "Y") >= (float)Get(frame, "Y") &&
                    (float)Get(rect, "Bottom") <= (float)Get(frame, "Bottom") && ReferenceEquals(button, Call(panel, "Hit", At(button))),
                    "the scrolled " + action + " is fully visible and hit-tested at the drawn position");
                Picture(picture, width, height);
                for (int i = 0; i < steps; i++) Wheel(120);
                Require((float)Get(panel, "scroll") == 0 && before == (long)Get(panel, "LayoutBuilds") &&
                    measures == (int)Get(Get(state, "Layout"), "MeasurementCount"), "scrolling reuses the prepared page and glyphs");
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
                    byte[] fixture = i == 6 ? Pulses() : i == 0 ? SoloScan() : (byte[])NativeInstrumentLibraryChecks.Sample.Clone();
                    fixture[25] = (byte)(80 + i);
                    string name = i == 6 ? new string('曲', 40) : i == 0 ? "独奏测试" : "测试 " + (i + 1);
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
                Viewport(960, 760, 1);
                Click("Detail");
                var solo = Parts();
                Require(Text().Contains("原曲 00:08") && Text().Contains(warning), "scan shows original duration and weapon warning");
                foreach (int type in new[] { 4057, 4372, 4715, 508, 507 })
                {
                    var row = DetailRow(solo, type);
                    string label = type == 508 || type == 507 ? "长音补弹" : "和弦独奏";
                    Require(row.Length >= 4 && row[1] == "已改编" && row.Last() == "00:08" &&
                        string.Concat(row.Skip(2).Take(row.Length - 3)).Contains(label),
                        "the scan displays the item-specific arrangement and unchanged time " + type);
                }
                var play = Commands("Play").Single();
                Require((bool)Get(play, "Enabled") && ReferenceEquals(play, Call(panel, "Hit", At(play))) &&
                    (float)Get(Get(Get(play, "Element"), "Rect"), "Bottom") <= (float)Get(Get(panel, "frame"), "Bottom"),
                    "the scan Play button is fully visible and interactive");
                Picture("solo");
                Click("Back");
                Click("Previous"); Click("Help");
                string help = Text();
                Require(help.Contains(".mid / .midi") && help.Contains("Mutopia Project") && help.Contains(".mid file") &&
                    help.Contains("MIDI file") && help.Contains("下载") && help.Contains("MuseScore Studio") &&
                    help.Contains("「文件」→「导出」") && help.Contains("格式选 MIDI"),
                    "MIDI help identifies the file types, download links and editor export command");
                Picture("midi");
                Viewport(800, 400, 1);
                Require((float)Get(panel, "maxScroll") == 0 && (bool)Get(Commands("Import").Single(), "Enabled"),
                    "both recommendations and Import fit the compact window without scrolling");
                foreach (string site in new[] { "www.mutopiaproject.org", "musescore.org" })
                {
                    var label = Parts().Single(p => ((string)Get(Get(p, "Element"), "Text")).Contains(site));
                    Require(Get(label, "Action").ToString() == "None" && Get(Get(label, "Element"), "Kind").ToString() == "Text",
                        "the complete address stays together as plain text " + site);
                }
                Picture("midi-compact", 800, 400);
                Viewport(800, 320, 1);
                ScrollToButton("Import", "midi-scrolled", 800, 320);
                Viewport(1280, 900, 1.5f);
                Require(Text() == help, "rescaling preserves the complete help text and import action");
                Require(Parts().All(p => !((string)Get(Get(p, "Element"), "Text")).StartsWith("」", StringComparison.Ordinal)),
                    "the closing quote of an instruction stays with its menu label");
                Picture("midi-scaled", 1280, 900);
                Click("Back"); Click("Detail");
                Require(Parts().Count(p => (int)Get(p, "Item") > 0) == 8 && Text().Contains(warning) &&
                    !Text().Contains("手持") && !Text().Contains("时长已计入"), "detail shows all eight real versions without held-item decoration");
                Require(Text().Contains("演奏内容") && Text().Contains("版本时长"),
                    "detail identifies each part and its version time");
                CheckVersions(Parts(), worker.Current.Entries[0].Song);
                ScrollToButton("Play", "versions-scaled", 1280, 900);
                Viewport(960, 760, 1);
                Require((float)Get(Get(Get(Commands("Play").Single(), "Element"), "Rect"), "Bottom") <= (float)Get(Get(panel, "frame"), "Bottom"),
                    "the standard pulse detail fits its entire Play button before scrolling");
                Picture("versions");
                Click("Back"); Click("Delete");
                Require(Commands("Confirm").Length == 1 && worker.Current.Entries.Count == 7 &&
                    Text().Contains(worker.Current.Entries[0].Name) && Text().Contains("保留原文件"),
                    "confirmation names the full song and keeps the original file");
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
                Main.screenWidth = (int)oldScreen.X; Main.screenHeight = (int)oldScreen.Y; PlayerInput.CacheOriginalScreenDimensions();
                Main.screenWidth = oldWidth; Main.screenHeight = oldHeight;
                NativeBlueprintUiChecks.SetScale(oldScale);
                typeof(Main).GetField("_uiScaleMatrix", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, oldMatrix);
                PlayerInput.ScrollWheelDelta = oldWheel; PlayerInput.ScrollWheelDeltaForUI = oldUiWheel;
                foreach (var id in entries) if ((bool)Call(library, "Delete", id)) Wait();
            }
        }
    }
}
