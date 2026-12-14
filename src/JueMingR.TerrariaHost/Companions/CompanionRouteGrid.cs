using System;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 长期路线层的地形快照：主线程按格抄一份有界区域，后台线程只读这份副本。
    //
    // 为什么不让后台线程直接读 Main.tile：原版格子会被拆建、世界更新和多人补节区改写，
    // 换世界时整个数组还会被换掉。后台线程直接读原数组，既可能读到改了一半的格子，
    // 也可能读到已经作废的数组；抄成副本后两边不再共享任何可变状态。
    //
    // 快照只按"格"分类，不记像素级几何：每一脚具体怎么走由短期现选层按真实身体推演，
    // 路线层只给方向，所以这里的判断故意粗，宁可少给一条路线也不给一条走不通的。
    //
    // 只允许在游戏线程调用 Capture；Cells 之后只读。
    internal sealed class CompanionRouteGrid
    {
        internal const byte Air = 1, Solid = 2, Platform = 4, Unknown = 8;
        // 区域上限：96 格宽 × 64 格高 = 6144 格，一次请求最多抄这么多。
        internal const int MaxWidth = 96, MaxHeight = 64;
        private const int MarginX = 16, MarginY = 10;
        // 身体占三格高：脚下三格必须空。
        private const int BodyRows = 3;
        private const int MaxReach = 6;

        internal int OwnerKey;
        internal int JobId, Left, Top, Width, Height;
        internal byte[] Cells;
        internal int TerrainHash;
        internal int StartX, StartY, GoalX, GoalY;
        internal int WorldWidth, WorldHeight;
        internal Vector2 RequestGoal;
        internal uint CapturedAt;
        // 身体能力（与地形同一时刻抄下来）：能跳多高、能横跨多远、能落多深。
        internal int MaxRiseRows, ReachColumns, MaxDropRows;
        internal bool CanDropThrough;

        internal static CompanionRouteGrid Capture(Player body, CompanionMobilitySnapshot state, Vector2 feet, Vector2 goal, uint now, bool walkDoors)
        {
            int startX = (int)Math.Floor(feet.X / 16f);
            int startY = (int)Math.Round(feet.Y / 16f);
            int goalX = (int)Math.Floor(goal.X / 16f);
            int goalY = (int)Math.Round(goal.Y / 16f);

            // 区域：起点到目标的跨度放得下时，以跨度中点为中心铺满上限（96×64）。
            // 绕路常常要往回走，只包住起点和目标的那一小块会把真正的路切掉
            // （实测要绕到起点左侧 25 格的下层，小区域直接判成无路）。
            // 跨度本身超过上限时保住起点、朝目标方向截断：目标太远时给的是"朝目标走"的一段。
            int spanLeft = Math.Min(startX, goalX), spanRight = Math.Max(startX, goalX);
            int spanTop = Math.Min(startY, goalY), spanBottom = Math.Max(startY, goalY);
            int left, right, top, bottom;
            if (spanRight - spanLeft + 1 <= MaxWidth)
            {
                left = (spanLeft + spanRight) / 2 - MaxWidth / 2;
                right = left + MaxWidth - 1;
            }
            else if (goalX >= startX) { left = startX - MarginX; right = left + MaxWidth - 1; }
            else { right = startX + MarginX; left = right - MaxWidth + 1; }
            if (spanBottom - spanTop + 1 <= MaxHeight)
            {
                top = (spanTop + spanBottom) / 2 - MaxHeight / 2;
                bottom = top + MaxHeight - 1;
            }
            else if (goalY >= startY) { top = startY - MarginY; bottom = top + MaxHeight - 1; }
            else { bottom = startY + MarginY; top = bottom - MaxHeight + 1; }
            // 贴边时整体平移进世界范围，不缩小区域。
            if (left < 0) { right -= left; left = 0; }
            if (top < 0) { bottom -= top; top = 0; }
            if (right > Main.maxTilesX - 1) { left -= right - (Main.maxTilesX - 1); right = Main.maxTilesX - 1; }
            if (bottom > Main.maxTilesY - 1) { top -= bottom - (Main.maxTilesY - 1); bottom = Main.maxTilesY - 1; }
            if (left < 0) left = 0;
            if (top < 0) top = 0;

            var grid = new CompanionRouteGrid
            {
                Left = left,
                Top = top,
                Width = Math.Max(1, right - left + 1),
                Height = Math.Max(1, bottom - top + 1),
                StartX = startX,
                StartY = startY,
                GoalX = goalX,
                GoalY = goalY,
                WorldWidth = Main.maxTilesX,
                WorldHeight = Main.maxTilesY,
                RequestGoal = goal,
                CapturedAt = now,
            };
            grid.Cells = new byte[grid.Width * grid.Height];
            grid.Fill(walkDoors ? body.height : 0);
            grid.CaptureCapabilities(body, state);
            return grid;
        }

        // 主线程逐格分类。斜砖、半砖一律按实心算；家具、植物这类非实心装饰按空算，
        // 到底挡不挡由现选层按真实碰撞推演。
        private void Fill(int height)
        {
            int hash = 17;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    byte kind = Classify(Left + x, Top + y);
                    // A complete, unlocked door may connect two floor spans.
                    // Only the worker sees that possibility. Actual collision
                    // stays solid until the actor observes the open structure.
                    if (height > 0 && kind == Solid)
                    {
                        ushort type = Main.tile[Left + x, Top + y].type;
                        if ((type == Terraria.ID.TileID.ClosedDoor || type == Terraria.ID.TileID.TallGateClosed) &&
                            CompanionDoor.TryRead(new Point(Left + x, Top + y), out var door) && height <= door.Aperture.Height &&
                            Math.Abs(door.Aperture.Bottom - RequestGoal.Y) <= 32f &&
                            (door.SwingClear(1) || door.SwingClear(-1))) kind = Air;
                    }
                    Cells[y * Width + x] = kind;
                    hash = hash * 31 + kind;
                }
            }
            TerrainHash = hash;
        }

        // 游戏线程按原版格子分类；导航器判断"整只脚是否都踩在平台上"也用这一份。
        internal static byte Classify(int x, int y)
        {
            if (Main.tile == null || x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY) return Unknown;
            // 客机未加载的节区按未知处理：路线不把身体带进没核对过的地形。
            if (!WorldTileKnowledge.CellKnown(x, y)) return Unknown;
            Tile tile = Main.tile[x, y];
            if (tile == null) return Unknown;
            if (!tile.active() || tile.inActive()) return Air;
            ushort type = tile.type;
            // 先看 solidTop：原版平台同时带 tileSolid 与 tileSolidTop（Main.cs 8166-8167），
            // 只看 tileSolid 会把平台当实心，路线就再也不会"穿平台下去"。
            if (type < Main.tileSolidTop.Length && Main.tileSolidTop[type]) return Platform;
            if (type < Main.tileSolid.Length && Main.tileSolid[type]) return Solid;
            return Air;
        }

        // Use both phases of the same full jump as the selector. Ignoring
        // ascent after release disconnects otherwise reachable return platforms.
        // One tile of margin remains for takeoff offsets and coarse clearance.
        private void CaptureCapabilities(Player body, CompanionMobilitySnapshot state)
        {
            float gravity = Math.Max(0.02f, Math.Abs(state.Gravity));
            float speed = Math.Max(0f, state.JumpSpeed - gravity);
            int hold = state.JumpHeight + 1;
            int coast = (int)(speed / gravity);
            float rise = (hold + coast) * speed - gravity * coast * (coast + 1) * .5f;
            MaxRiseRows = Math.Max(1, (int)(rise / 16f) - 1);
            int fallFrames = (int)Math.Ceiling(Math.Sqrt(2f * rise / gravity));
            int reach = (int)(Math.Max(0.5f, state.Speed) * (hold + coast + fallFrames) / 16f) - 1;
            ReachColumns = Math.Min(MaxReach, Math.Max(1, reach));
            MaxDropRows = CompanionFallSafety.MaxSafeDropRows(body);
            // 平台下穿由现选层按真实几何判定；粗路线只在脚下确实是平台时提出这种走法。
            CanDropThrough = true;
        }

        internal byte Cell(int x, int y)
        {
            int cx = x - Left, cy = y - Top;
            // 区域外一律按未知：路线不会把身体带出已经核对过的范围。
            if (cx < 0 || cy < 0 || cx >= Width || cy >= Height) return Unknown;
            return Cells[cy * Width + cx];
        }

        // Only an in-snapshot hole on a required footing or at a reachable
        // frontier can ask the host for data. Snapshot boundaries are local
        // search limits and must never be submitted as network dependencies.
        internal Point? MissingStand(int x, int y)
        {
            for (int row = y; row >= y - BodyRows; row--)
                if (Inside(x, row) && Cell(x, row) == Unknown) return new Point(x, row);
            return null;
        }

        internal bool Passable(int x, int y) => (Cell(x, y) & (Solid | Unknown)) == 0;

        internal bool Support(int x, int y) => (Cell(x, y) & (Solid | Platform)) != 0;

        // 落脚格：(x,y) 能托住身体，且上方三格不挡。
        internal bool Standable(int x, int y)
        {
            if (!Support(x, y)) return false;
            for (int row = 1; row <= BodyRows; row++)
                if (!Passable(x, y - row)) return false;
            return true;
        }

        // 闭区间走廊：这一段身体经过的格子都不挡。
        internal bool Corridor(int x0, int x1, int y0, int y1)
        {
            int from = Math.Min(x0, x1), to = Math.Max(x0, x1);
            for (int x = from; x <= to; x++)
                for (int y = y0; y <= y1; y++)
                    if (!Passable(x, y)) return false;
            return true;
        }

        // 从 y 行往下第一个能托住身体的行；没有返回 -1。
        internal int FirstSupportBelow(int x, int y)
        {
            for (int row = y; row <= Top + Height - 1; row++)
            {
                if (Cell(x, row) == Unknown) break;
                if (Support(x, row)) return row;
            }
            return -1;
        }

        internal bool Inside(int x, int y) => x >= Left && y >= Top && x < Left + Width && y < Top + Height;

        internal bool InWorld(int x, int y) => x >= 0 && y >= 0 && x < WorldWidth && y < WorldHeight;

        // 起点：身体多半正站在格子上；空中时取脚下第一个能站的位置。
        internal bool TryStart(out Point start)
        {
            for (int row = StartY; row <= StartY + MaxDropRows; row++)
            {
                if (!Inside(StartX, row)) break;
                if (Standable(StartX, row)) { start = new Point(StartX, row); return true; }
            }
            start = default;
            return false;
        }

        // 目标：主人脚下的格子，旁边两格内有能站的位置就算。
        internal bool TryGoal(out Point goal)
        {
            goal = default;
            if (!Inside(GoalX, GoalY)) return false;
            int best = int.MaxValue;
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int x = GoalX + dx, y = GoalY + dy;
                    if (!Standable(x, y)) continue;
                    int distance = dx * dx + dy * dy;
                    if (distance >= best) continue;
                    best = distance;
                    goal = new Point(x, y);
                }
            return best != int.MaxValue;
        }
    }
}
