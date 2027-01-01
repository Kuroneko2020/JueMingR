using System;
using System.Collections.Generic;
using HarmonyLib;
using JueMingR.Features.Instruments;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeInstrumentBarChecks
    {
        internal static void Run(object context, InstrumentSong fixture)
        {
            var shell = Get(context, "Shell");
            var input = Get(context, "Input");
            var player = Get(Get(context, "InstrumentLibrary"), "Player");
            var focus = Get(input, "foregroundWindow");
            var scale = AccessTools.Field(typeof(Main), "_uiScaleMatrix");
            var originalScale = Main.UIScaleMatrix;
            var local = Main.LocalPlayer;
            bool Sample(Vector2 logical, bool left)
            {
                var pixel = Vector2.Transform(logical, Main.UIScaleMatrix);
                Main.keyState = default;
                PlayerInput.MouseInfo = new MouseState((int)Math.Round(pixel.X), (int)Math.Round(pixel.Y), 0,
                    left ? ButtonState.Pressed : ButtonState.Released, ButtonState.Released, ButtonState.Released,
                    ButtonState.Released, ButtonState.Released);
                Call(input, "BeginUpdate");
                Call(shell, "BeforeInput");
                var tokens = new List<string>();
                if (left) tokens.Add("Mouse1");
                Call(input, "AfterNativeMouse", tokens);
                PlayerInput.Triggers.Reset();
                Main.mouseLeft = PlayerInput.Triggers.Current.MouseLeft = tokens.Contains("Mouse1");
                PlayerInput.Triggers.Update();
                Call(input, "AfterMapping");
                Call(input, "AfterKeyboardRefresh");
                Call(shell, "ProcessInput");
                return tokens.Count == 0;
            }

            try
            {
                Call(shell, "CloseAndSubmitPosition");
                Main.blockMouse = Main.playerInventory = local.mouseInterface = false;
                foreach (float factor in new[] { 1f, 1.5f })
                {
                    scale.SetValue(null, Matrix.CreateScale(factor, factor, 1));
                    Sample(Vector2.Zero, false);
                    Require((bool)Call(player, "Start", "bar", "长曲名测试" + new string('曲', 68), fixture),
                        "prepared harp score opens in game without the library");
                    float bottom = PlayerInput.OriginalScreenSize.Y / factor;
                    var pause = new Vector2(54, bottom - 41);
                    Sample(pause, false);
                    Require((bool)Get(player, "Playing") && !local.mouseInterface && !(bool)Get(shell, "OwnsPointer"),
                        "hover alone cannot suppress native instrument use");
                    local.itemAnimation = 3;
                    Require(Sample(pause, true) && (bool)Get(shell, "InstrumentBarCaptured") && local.itemAnimation == 3 &&
                        !(bool)Call(Get(input, "Hotkeys"), "IsNew", 256) && !Main.mouseLeft &&
                        !PlayerInput.Triggers.Current.MouseLeft, "a real Mouse1 is captured even during an ongoing native animation");
                    local.itemAnimation = 0;
                    var bar = Get(shell, "instrumentBar");
                    Call(bar, "Prepare", player, FontAssets.MouseText.Value);
                    var title = Get(bar, "name");
                    object measures = GetOptional(bar, "Measurements");
                    for (int i = 0; i < 120; i++) Call(bar, "Prepare", player, FontAssets.MouseText.Value);
                    Require(ReferenceEquals(title, Get(bar, "name")) &&
                        Equals(measures, GetOptional(bar, "Measurements")) && ((string)Get(title, "Text")).EndsWith("…"),
                        "stable play bar reuses truncated glyph layout for 120 draws");
                    var track = Get(bar, "Track");
                    Vector2 At(float ratio) => new Vector2((float)Get(track, "X") + ratio * (float)Get(track, "Width"), pause.Y);
                    var stop = Get(bar, "Stop");
                    var end = new Vector2((float)Get(stop, "X") + 20, pause.Y);
                    Require(Sample(end, true), "holding Mouse1 beyond the first button retains its tail");
                    Sample(end, false);
                    Require((bool)Get(player, "Playing") && !(bool)Get(shell, "InstrumentBarCaptured"),
                        "release on another button commits neither action");
                    Sample(pause, true); Sample(pause, false);
                    Require(!(bool)Get(player, "Playing"), "pause commits on release");
                    Sample(At(.25f), true); Sample(At(.75f), true);
                    Require((bool)Get(player, "Dragging") && Math.Abs((double)Get(player, "Progress") - .75) < .01,
                        "captured drag follows the source ratio");
                    Sample(At(.5f), false);
                    double mid = (double)Get(player, "Progress");
                    Require(Math.Abs(mid - .5) < .01 && !(bool)Get(player, "Dragging") && !(bool)Get(player, "Playing"),
                        "a paused seek commits the released coordinate and stays paused");
                    Sample(At(.1f), true);
                    Set(input, "foregroundWindow", (Func<IntPtr>)(() => IntPtr.Zero));
                    Sample(At(.9f), false);
                    Set(input, "foregroundWindow", focus);
                    Sample(pause, false); Sample(pause, false);
                    Require(!(bool)Get(player, "Dragging") && (double)Get(player, "Progress") == mid &&
                        !(bool)Get(player, "Playing"), "lost focus discards the unconfirmed drag");
                    local.HeldItem.TurnToAir(); Call(player, "Poll");
                    var reasonPoint = new Vector2(54, bottom - 105);
                    Require(Sample(reasonPoint, true) && (bool)Get(shell, "InstrumentBarCaptured"),
                        "the visible reason row takes its own click even before the next draw");
                    Sample(reasonPoint, false);
                    Sample(pause, true); Sample(pause, false);
                    Require(!(bool)Get(player, "Playing") && !(bool)Get(player, "CanPlay"), "disabled play cannot resume with an empty hand");
                    Sample(pause, true);
                    local.HeldItem.SetDefaults(508); Call(player, "Poll");
                    Sample(pause, false);
                    Require(!(bool)Get(player, "Playing"), "equipping during a disabled press cannot activate its release");
                    Sample(pause, true); Sample(pause, false);
                    Require((bool)Get(player, "Playing"), "a new press after equipping a playable harp resumes");
                    Sample(At(.4f), true); Sample(At(-.25f), false);
                    Require((bool)Get(player, "Playing") && (double)Get(player, "Progress") == 0,
                        "dragging off the left edge clamps to the start and retains playback");
                    Sample(end, true); Sample(end, false);
                    Require(!(bool)Get(player, "Visible") && Sample(end, true) == false,
                        "an ended song leaves no invisible input target");
                    Sample(end, false);
                }
            }
            finally
            {
                Set(input, "foregroundWindow", focus);
                scale.SetValue(null, originalScale);
                Call(shell, "CancelInstrumentBar");
                Call(player, "Stop");
                local.itemAnimation = 0;
                local.HeldItem.SetDefaults(508);
                Sample(Vector2.Zero, false);
            }
        }
    }
}
