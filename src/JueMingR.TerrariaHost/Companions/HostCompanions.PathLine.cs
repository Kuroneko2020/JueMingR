using System;
using JueMingR.TerrariaHost.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // 路径线第一版：只画近处短线——现选层当前这一步推演出来的那一小段轨迹。
        // 长线（整条路线）不在这一版；这里只画线，不加任何色罩或区域着色。
        //
        // 与队友名字同一个绘制接缝（原版 DrawPlayerChatBubbles 之后）：那个批次里
        // 世界坐标经 ToScreenPosition 换算后直接可画，投影与名字一致。
        private static readonly Color PathLineColor = new Color(120, 220, 255, 220);
        private const float PathLineWidth = 2f;
        // 现选层单步窗口上限 120 帧，轨迹点数不超过 121。
        private readonly Vector2[] pathLineTrail = new Vector2[160];

        internal void DrawCompanionPathLines()
        {
            if (bodies.Count == 0 || !ArchiveIdentityCurrent() || !WorldPresentation.CanDraw || Main.spriteBatch == null) return;
            var pixel = TextureAssets.MagicPixel?.Value;
            if (pixel == null) return;
            foreach (var actor in actors.Values)
            {
                var body = actor.Body;
                if (!actor.Ready || actor.Closing || body.dead || body.ghost || !body.active ||
                    !ReferenceEquals(Owned(body), actor) || !actor.Preferences.PathLineEnabled) continue;
                int count = actor.Behavior.Navigator.CopyPredictedTrail(pathLineTrail);
                if (count <= 0) continue;
                var offset = new Vector2(body.width * .5f, body.height * .5f);
                Vector2 previous = (body.Center + body.netOffset).ToScreenPosition();
                for (int i = 0; i < count; i++)
                {
                    Vector2 point = (pathLineTrail[i] + offset).ToScreenPosition();
                    DrawSegment(pixel, previous, point);
                    previous = point;
                }
            }
        }

        private static void DrawSegment(Texture2D pixel, Vector2 from, Vector2 to)
        {
            var delta = to - from;
            float length = delta.Length();
            if (!(length >= .5f) || float.IsInfinity(length)) return;
            // 明确取 1×1 源再按目标长度缩放：给 null 源矩形会把整张 MagicPixel 画出来。
            Main.spriteBatch.Draw(pixel, from, new Rectangle(0, 0, 1, 1), PathLineColor,
                (float)Math.Atan2(delta.Y, delta.X), Vector2.Zero, new Vector2(length, PathLineWidth), SpriteEffects.None, 0);
        }
    }
}
