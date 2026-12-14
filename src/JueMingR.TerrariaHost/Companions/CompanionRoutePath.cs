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
        // Reuse the immutable worker edges for presentation. Steering and
        // progress continue to score the original foot-to-foot polyline.
        internal CompanionRouteMove[] Moves;
        // 这条路线是为哪个目标算的；主人走远了就作废。
        internal Vector2 RequestGoal;
        internal int TerrainHash;
        internal float Length;
        internal bool Partial;
        private float[] along;
        private int cursor;
        // Presentation reads progress but must not call Observe or move it.
        internal int Cursor => cursor;
        // Search one local stretch during the many simulated steps. Only real
        // observations move the cursor, never the order in which candidates run.
        private const int PreviewSegments = 24;

        internal static CompanionRoutePath From(CompanionRouteResult result)
        {
            if (result.Nodes == null || result.Nodes.Length == 0) return null;
            var cells = new Point[result.Nodes.Length + 1];
            cells[0] = new Point(result.StartX, result.StartY);
            Array.Copy(result.Nodes, 0, cells, 1, result.Nodes.Length);
            var points = new Vector2[cells.Length];
            var along = new float[cells.Length];
            float length = 0f;
            for (int i = 0; i < cells.Length; i++)
            {
                points[i] = new Vector2(cells[i].X * 16 + 8, cells[i].Y * 16);
                if (i > 0) length += Vector2.Distance(points[i - 1], points[i]);
                along[i] = length;
            }
            if (length <= 0f) return null;
            return new CompanionRoutePath
            {
                Cells = cells,
                Points = points,
                Moves = result.Moves,
                RequestGoal = result.RequestGoal,
                TerrainHash = result.TerrainHash,
                Partial = result.Status == CompanionRouteStatus.Partial,
                along = along,
                Length = length,
            };
        }

        internal float Observe(Vector2 feet, out float off, bool attach = false)
        {
            float remaining = Project(feet, out off, out int segment, attach);
            cursor = segment;
            return remaining;
        }

        internal float Remaining(Vector2 feet, out float off) => Project(feet, out off, out _, false);

        private float Project(Vector2 feet, out float off, out int segment, bool attach)
        {
            float best = float.MaxValue, bestAlong = 0f;
            int first = attach ? 0 : Math.Max(0, cursor - 3);
            int end = attach ? Points.Length - 1 : Math.Min(Points.Length - 1, cursor + PreviewSegments);
            segment = first;
            for (int i = first; i < end; i++)
            {
                Vector2 a = Points[i], ab = Points[i + 1] - a;
                float lengthSquared = ab.LengthSquared();
                if (lengthSquared <= 0f) continue;
                float t = MathHelper.Clamp(Vector2.Dot(feet - a, ab) / lengthSquared, 0f, 1f);
                float distance = Vector2.DistanceSquared(feet, a + ab * t);
                if (distance >= best) continue;
                best = distance;
                bestAlong = along[i] + (along[i + 1] - along[i]) * t;
                segment = i;
            }
            off = (float)Math.Sqrt(best);
            return Math.Max(0f, Length - bestAlong);
        }

        // 身体卡住时，把离它最近的那一段记成"走不通"，下次搜索不再选它。
        internal void BlockNearestSegment(int ownerKey, Vector2 feet, uint now)
        {
            if (Cells.Length < 2) return;
            Project(feet, out _, out int segment, false);
            CompanionRoutePlanner.Block(ownerKey, Cells[segment], Cells[segment + 1], TerrainHash, now);
        }
    }
}
