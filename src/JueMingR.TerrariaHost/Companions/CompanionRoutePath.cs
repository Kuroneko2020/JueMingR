using System;
using Microsoft.Xna.Framework;

namespace JueMingR.TerrariaHost.Companions
{
    // 路线层交给现选层的"方向"：一条从出发点通向目标的粗折线，不含任何脚步。
    //
    // 为什么只给折线：路线层是粗格子、后台算的，它不知道身体这一帧到底能跳多高、落在哪一格。
    // 如果它写死"站到这一格、再跳到那一格"，身体真实的一跳只要和预估不一样，整条路线就作废。
    // 所以现选层不追某个点，而是按"沿这条折线还剩多远、离它有多偏"给每个备选动作打分，
    // 由它自己决定怎么走；路线只负责说明大方向，不否决任何动作。
    //
    // 落点不在预估的那一格也没关系：只要它在这条折线上更靠后，就算进展。
    internal sealed class CompanionRoutePath
    {
        // 折线经过的落脚格（粗格子）与对应的世界坐标脚点。
        internal Point[] Cells;
        internal Vector2[] Points;
        // 这条路线是为哪个目标算的；主人走远了就作废。
        internal Vector2 RequestGoal;
        internal int TerrainHash;
        internal float Length;

        internal static CompanionRoutePath From(CompanionRouteResult result)
        {
            var cells = new Point[result.Nodes.Length + 1];
            cells[0] = new Point(result.StartX, result.StartY);
            Array.Copy(result.Nodes, 0, cells, 1, result.Nodes.Length);
            var points = new Vector2[cells.Length];
            float length = 0f;
            for (int i = 0; i < cells.Length; i++)
            {
                points[i] = new Vector2(cells[i].X * 16 + 8, cells[i].Y * 16);
                if (i > 0) length += Vector2.Distance(points[i - 1], points[i]);
            }
            return new CompanionRoutePath
            {
                Cells = cells,
                Points = points,
                RequestGoal = result.RequestGoal,
                TerrainHash = result.TerrainHash,
                Length = length,
            };
        }

        // 从 feet 出发沿折线还剩多远；off 是离折线有多偏。
        // 折线只有几十个点，调用方在推演里逐帧问也负担得起。
        internal float Remaining(Vector2 feet, out float off) => Remaining(feet, out off, out _);

        internal float Remaining(Vector2 feet, out float off, out int segment)
        {
            off = 0f;
            segment = 0;
            if (Points.Length == 0) return 0f;
            if (Points.Length == 1) { off = Vector2.Distance(feet, Points[0]); return off; }
            float best = float.MaxValue, bestAlong = 0f, along = 0f;
            for (int i = 0; i + 1 < Points.Length; i++)
            {
                Vector2 a = Points[i], ab = Points[i + 1] - a;
                float lengthSquared = ab.LengthSquared();
                if (lengthSquared > 0f)
                {
                    float t = Vector2.Dot(feet - a, ab) / lengthSquared;
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float distance = Vector2.Distance(feet, a + ab * t);
                    if (distance < best)
                    {
                        best = distance;
                        bestAlong = along + (float)Math.Sqrt(lengthSquared) * t;
                        segment = i;
                    }
                }
                along += (float)Math.Sqrt(lengthSquared);
            }
            off = best == float.MaxValue ? 0f : best;
            return Math.Max(0f, along - bestAlong);
        }

        // 身体卡住时，把离它最近的那一段记成"走不通"，下次搜索不再选它。
        internal void BlockNearestSegment(Vector2 feet, uint now)
        {
            if (Cells.Length < 2) return;
            Remaining(feet, out _, out int segment);
            CompanionRoutePlanner.Block(Cells[segment], Cells[segment + 1], TerrainHash, now);
        }
    }
}
