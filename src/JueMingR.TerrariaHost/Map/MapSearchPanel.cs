using System;
using JueMingR.Features.Exploration;
using JueMingR.Features.Text;
using JueMingR.TerrariaHost.F5;
using JueMingR.TerrariaHost.Guidance;
using JueMingR.TerrariaHost.Input;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;

namespace JueMingR.TerrariaHost.Map
{
    internal enum SearchAction { None, Field, Clear, Find, Track, Previous, Next, Locate, Stop, Frame }

    internal readonly struct MapSearchHit
    {
        internal readonly SearchAction Action;
        internal readonly F5Rect Rect;
        internal readonly TrackedLocation Row;
        internal readonly MapSearchTarget Target;
        internal MapSearchHit(SearchAction action, F5Rect rect, MapSearchTarget target = null, TrackedLocation row = null)
        { Action = action; Rect = rect; Target = target; Row = row; }
        internal bool Matches(MapSearchHit other) => Action == other.Action && Target == other.Target && Row == other.Row;
    }

    // Physical map pixels. Only the owning layer publishes this geometry
    // after the native draw succeeds, including when several Updates share it.
    internal sealed class MapSearchPanel
    {
        private static readonly string[] Numbers = { "1", "2", "3" };
        private static readonly string[,] Pages = { { "1 / 1", "1 / 2", "1 / 3" }, { null, "2 / 2", "2 / 3" }, { null, null, "3 / 3" } };
        private readonly MapSearchHit[] hits = new MapSearchHit[12];
        private readonly F5Element[] buttons = new F5Element[12];
        private readonly MapSearchFrames frames = new MapSearchFrames();
        private readonly GuidanceText[] names = { new GuidanceText(), new GuidanceText(), new GuidanceText() };
        private readonly GuidanceText[] distances = { new GuidanceText(), new GuidanceText(), new GuidanceText() };
        private readonly GuidanceText status = new GuidanceText();
        private readonly SingleLineEditView field = new SingleLineEditView();
        private readonly UiTextMetrics metrics = new UiTextMetrics();
        private TextEditBuffer measured;
        private long revision, caret;
        private string composing;
        private float fieldWidth;
        private int count;
        internal F5Rect Bounds { get; private set; }
        internal DynamicSpriteFont Font { get; private set; }
#if DEBUG
        internal int FieldLayouts, ButtonLayouts;
#endif

        internal MapSearchHit Hit(float x, float y)
        {
            if (!Bounds.Contains(x, y)) return frames.Hit(x, y);
            for (int i = 0; i < count; i++)
                if (hits[i].Rect.Contains(x, y)) return hits[i];
            return default;
        }

        private F5Size Measure(string value, float scale)
        {
            var size = metrics.Measure(Font, value);
            return new F5Size(size.Width * scale + 4, size.Height * scale + 4, size.OffsetX * scale - 2, size.OffsetY * scale - 2);
        }

        internal bool Draw(MapView view, MapSearchSession search, HostInputState input, TextEditBuffer draft,
            bool editing, string composition, string error, MapSearchHit pressed)
        {
            var font = FontAssets.MouseText?.Value;
            var pixel = TextureAssets.MagicPixel?.Value;
            if (font == null || pixel == null || pixel.IsDisposed || view.Width < 370) return false;
            if (!ReferenceEquals(Font, font))
            {
                Font = font;
                Array.Clear(buttons, 0, buttons.Length);
                measured = null;
            }
            var selection = search.Selection;
            frames.Draw(view, selection, pixel, font);
            var batch = Main.spriteBatch;
            var skin = TextureAssets.InventoryBack?.Value;
            var tracks = selection.Tracking;
            float width = Math.Min(view.Width - 24, 412);
            float y = 50;
            string message = editing ? error ?? draft.Error ?? search.Message : search.Message;
            bool hasResults = selection.Selected != null;
            int rows = tracks.Count + (search.Bar ? 1 : 0) + (hasResults ? 1 : 0) + (message != null ? 1 : 0);
            Bounds = new F5Rect(12, y - 8, width, rows * 38 + 12);
            UiSurface.Panel(batch, pixel, Bounds, skin, Color.White, fractionalSurface: true);
            int mx = input.PhysicalMapX, my = input.PhysicalMapY;
            if (Bounds.Contains(Main.mouseX, Main.mouseY)) view.HoverOwner = this;
            count = 0;
            float right = Bounds.Right - 8;
            if (search.Bar)
            {
                var rect = new F5Rect(20, y, width - 184, 34);
                hits[count++] = new MapSearchHit(SearchAction.Field, rect);
                DrawField(draft, editing, composition, rect, pixel, view);
                Add(SearchAction.Clear, right - 164, 32);
                Add(SearchAction.Find, right - 128, 62);
                Add(SearchAction.Track, right - 62, 62, selection.Selected);
                y += 38;
                if (hasResults)
                {
                    var list = selection.Matches;
                    int index = 0;
                    while (list[index] != selection.Selected) index++;
                    Add(SearchAction.Previous, 20, 46, list[(index + list.Count - 1) % list.Count]);
                    Add(SearchAction.Next, 144, 46, list[(index + 1) % list.Count]);
                    F5ControlRenderer.DrawScaledOutline(batch, font, Pages[index, list.Count - 1], new Vector2(84, y + 6), Color.White, .75f);
                    y += 38;
                }
                if (message != null)
                {
                    status.Prepare(font, message, .70f, width - 20);
                    status.Draw(batch, new Vector2(22, y + 17 - status.Height / 2), Matrix.Identity, Color.LightYellow);
                    y += 38;
                }
            }
            for (int i = 0; i < tracks.Count; i++)
            {
                var track = tracks[i];
                Add(SearchAction.Locate, 20, width - 202, track.Target, track);
                Add(SearchAction.Stop, right - 94, 94, null, track);
                names[i].Prepare(font, track.Target.Name, .7f, width - 234);
                distances[i].Prepare(font, track.DistanceText, .7f, 86);
                F5ControlRenderer.DrawScaledOutline(batch, font, Numbers[i], new Vector2(25, y + 6), Color.LightGreen, .75f);
                names[i].Draw(batch, new Vector2(46, y + 17 - names[i].Height / 2), Matrix.Identity,
                    track.Target.Visible ? hits[count - 2].Rect.Contains(mx, my) ? Color.Yellow : Color.LightGreen : Color.Gray);
                distances[i].Draw(batch, new Vector2(right - 102 - distances[i].Width, y + 17 - distances[i].Height / 2), Matrix.Identity, Color.White);
                y += 38;
            }
            Array.Clear(hits, count, hits.Length - count);
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                string label;
                switch (hit.Action)
                {
                    case SearchAction.Clear: label = "×"; break;
                    case SearchAction.Find: label = "搜索"; break;
                    case SearchAction.Track: label = "追踪"; break;
                    case SearchAction.Previous: label = "<"; break;
                    case SearchAction.Next: label = ">"; break;
                    case SearchAction.Stop: label = "停止追踪"; break;
                    default: continue;
                }
                var button = buttons[i];
                if (button == null || button.Text != label || button.Rect.X != hit.Rect.X || button.Rect.Y != hit.Rect.Y)
                {
                    buttons[i] = button = new F5Element(F5ElementKind.Button, hit.Rect, label, Measure(label, .70f), .70f, F5Command.None);
#if DEBUG
                    ButtonLayouts++;
#endif
                }
                bool enabled = hit.Action != SearchAction.Track || hasResults;
                F5ControlRenderer.Button(batch, pixel, skin, font, button, hit.Rect.Contains(mx, my), enabled, null,
                    subduedWhenDisabled: true, pressed: pressed.Matches(hit), transform: Matrix.Identity);
            }
            return true;

            void Add(SearchAction action, float x, float w, MapSearchTarget target = null, TrackedLocation row = null)
            {
                hits[count++] = new MapSearchHit(action, new F5Rect(x, y, w, 34), target, row);
            }
        }

        private void DrawField(TextEditBuffer draft, bool editing, string composition, F5Rect rect, Texture2D pixel, MapView frame)
        {
            if (measured != draft || revision != draft.Revision || caret != draft.CaretRevision || composing != composition || fieldWidth != rect.Width)
            {
                field.Prepare(draft, composition, rect.Width - 14, Measure);
                measured = draft;
                revision = draft.Revision;
                caret = draft.CaretRevision;
                composing = composition;
                fieldWidth = rect.Width;
#if DEBUG
                FieldLayouts++;
#endif
            }
            var batch = Main.spriteBatch;
            var source = new Rectangle(0, 0, 1, 1);
            int start = (int)rect.X + 6, y = (int)rect.Y + 5;
            batch.Draw(pixel, new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, 34), source, new Color(21, 32, 68));
            if (editing && field.SelectionRight > field.SelectionLeft)
                batch.Draw(pixel, new Rectangle(start + (int)field.SelectionLeft, y, (int)(field.SelectionRight - field.SelectionLeft), 24), source, Color.SteelBlue);
            if (!editing && field.Text.Length == 0)
                F5ControlRenderer.DrawScaledOutline(batch, Font, "物块或 NPC 名称", new Vector2(start, y), Color.LightGray, .70f);
            else
                F5ControlRenderer.DrawScaledOutline(batch, Font, field.Text,
                    new Vector2(start - field.Size.OffsetX, rect.Y + (34 - field.Size.Height) / 2 - field.Size.OffsetY), Color.White, .70f);
            if (!editing) return;
            int x = start + (int)field.Caret;
            batch.Draw(pixel, new Rectangle(x, y, 1, 24), source, Color.White);
            if (F5ControlRenderer.TryImeAnchor(new F5Rect(x, y, 1, 24), rect, Matrix.Identity, frame.UiMatrix, out var anchor))
                Main.instance.SetIMEPanelAnchor(anchor, 0);
        }

        internal void Invalidate()
        {
            Array.Clear(hits, 0, hits.Length);
            frames.Clear();
            count = 0;
            measured = null;
        }
    }
}
