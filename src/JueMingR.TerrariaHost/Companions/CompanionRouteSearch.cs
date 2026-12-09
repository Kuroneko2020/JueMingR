using System;
using System.Collections.Generic;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal enum CompanionRouteMove { Walk, EdgeDrop, PlatformDrop, Jump, Flight }

    internal struct CompanionRouteStep
    {
        internal Vector2 Feet;
        internal CompanionRouteMove Move;
    }

    // 近处绕路：在窗口内用原版碰撞试走法，找一条能更接近目标的落脚点序列。
    // 走不通的边记在内存里（带地形指纹与过期时间），下次搜索不再选它；不落盘。
    // 窗口外、长距离、钩爪/绳/轨道/坐骑/晶塔/开门都不在本步。
    internal sealed class CompanionRouteSearch
    {
        internal const int MaxExpansions = 160;
        internal const int MaxPredictions = 800;
        internal const int WindowTiles = 24;
        private const float Stride = 16f;
        private const uint BlockTicks = 600;

        private struct Node
        {
            internal Vector2 Feet;
            internal float Cost;
            internal int Parent;
            internal CompanionRouteMove Move;
        }

        private struct Blocked
        {
            internal uint Until;
            internal int Terrain;
        }

        private readonly List<Node> nodes = new List<Node>();
        private readonly List<int> open = new List<int>();
        private readonly HashSet<long> visited = new HashSet<long>();
        private readonly Dictionary<long, Blocked> blocked = new Dictionary<long, Blocked>();
        private int predictions;
        private bool windowLimited;
        // 上一次搜索是否真正到达目标；否则只返回窗口内最接近目标的落脚点。
        internal bool LastSearchReachedGoal { get; private set; }
        // 上一次搜索是否把能走的都走完了；预算或窗口用尽不算。
        internal bool LastSearchExhausted { get; private set; }
        internal int LastNodeCount { get; private set; }
        internal int LastPredictions { get; private set; }

        // 记录一条走不通的边；地形指纹变了或过期后自动失效。
        internal void Block(Vector2 from, Vector2 to, uint now) =>
            blocked[EdgeKey(from, to)] = new Blocked { Until = now + BlockTicks, Terrain = TerrainFingerprint(from, to) };

        internal bool IsBlocked(Vector2 from, Vector2 to, uint now)
        {
            if (!blocked.TryGetValue(EdgeKey(from, to), out var entry)) return false;
            if (now - entry.Until >= 0 && now >= entry.Until) { blocked.Remove(EdgeKey(from, to)); return false; }
            if (entry.Terrain != TerrainFingerprint(from, to)) { blocked.Remove(EdgeKey(from, to)); return false; }
            return true;
        }

        // 返回从当前脚下到目标（或窗口内最接近目标的落脚点）的走法序列；找不到任何进展时返回 false。
        internal bool TryFind(Player body, CompanionMobilitySnapshot state, Vector2 goal, uint now, out List<CompanionRouteStep> path) =>
            TryFindFrom(body, state, CompanionNativeContact.Feet(body), goal, now, out path);

        // 从任意落脚点出发搜索；用于"落下去之后还能不能出来"的确认。
        internal bool TryFindFrom(Player body, CompanionMobilitySnapshot state, Vector2 start, Vector2 goal, uint now,
            out List<CompanionRouteStep> path, int maxExpansions = MaxExpansions, int maxPredictions = MaxPredictions)
        {
            path = null;
            nodes.Clear();
            open.Clear();
            visited.Clear();
            predictions = 0;
            LastSearchReachedGoal = false;
            LastSearchExhausted = false;
            windowLimited = false;

            nodes.Add(new Node { Feet = start, Cost = 0f, Parent = -1, Move = CompanionRouteMove.Walk });
            visited.Add(Key(start));
            open.Add(0);
            int best = 0;
            float bestScore = Score(start, goal);
            int expansions = 0;

            while (open.Count > 0 && expansions < maxExpansions && predictions < maxPredictions)
            {
                int current = TakeBest(goal);
                if (current < 0) break;
                open.RemoveAt(open.IndexOf(current));
                expansions++;
                var node = nodes[current];
                float score = Score(node.Feet, goal);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = current;
                }
                if (Reached(node.Feet, goal)) { best = current; LastSearchReachedGoal = true; break; }

                bool goalAbove = (nodes[current].Feet.Y - goal.Y) * body.gravDir > 16f;
                for (int direction = -1; direction <= 1; direction += 2)
                {
                    // 只有被墙挡住或目标在上方时才生成跳法：平时走路不生成，省下大量扫掠。
                    if (Expand(body, current, direction, goal, now, ref best, ref bestScore) || goalAbove)
                        ExpandJump(body, state, current, direction, goal, now, ref best, ref bestScore);
                }
                ExpandDrop(body, current, goal, now, ref best, ref bestScore);
            }

            LastSearchExhausted = open.Count == 0 && !windowLimited;
            LastNodeCount = nodes.Count;
            LastPredictions = predictions;
            if (best == 0) return false;
            path = new List<CompanionRouteStep>();
            for (int index = best; index > 0; index = nodes[index].Parent)
                path.Add(new CompanionRouteStep { Feet = nodes[index].Feet, Move = nodes[index].Move });
            path.Reverse();
            return path.Count > 0;
        }

        private bool Expand(Player body, int from, int direction, Vector2 goal, uint now, ref int best, ref float bestScore)
        {
            var origin = nodes[from].Feet;
            var position = CompanionNativeContact.TopLeft(body, origin);
            var contact = CompanionNativeContact.PlatformContact.Native(body, false, false);
            var move = new Vector2(direction * Stride, Math.Max(.05f, body.gravity) * body.gravDir);
            predictions++;
            if (!CompanionNativeContact.TryMoveShape(body, body.width, body.height, position, move, contact, true, out var step))
                return false;
            if (step.Wall) return true;
            if (step.Ground)
            {
                var feet = FeetOf(body, step.Position);
                if (IsBlocked(origin, feet, now)) return false;
                Add(body, from, feet, CompanionRouteMove.Walk, nodes[from].Cost + Stride / 3f, goal, ref best, ref bestScore);
                return false;
            }
            // 走出边缘：落点必须摔不死。
            predictions++;
            var landing = CompanionFallSafety.Sweep(body, step.Position, Vector2.Zero, false);
            if (!CompanionFallSafety.LandingIsSafe(body, landing, step.Position.Y)) return false;
            var dropped = FeetOf(body, new Vector2(step.Position.X, landing.Y));
            if (IsBlocked(origin, dropped, now)) return false;
            Add(body, from, dropped, CompanionRouteMove.EdgeDrop, nodes[from].Cost + 4f, goal, ref best, ref bestScore);
            return false;
        }

        // 起跳与飞行：按起跳速度与水平速度扫整条弧线，落点必须能站；能飞时再加一条更远的弧线。
        private void ExpandJump(Player body, CompanionMobilitySnapshot state, int from, int direction, Vector2 goal,
            uint now, ref int best, ref float bestScore)
        {
            var origin = nodes[from].Feet;
            var position = CompanionNativeContact.TopLeft(body, origin);
            float speed = Math.Max(Math.Abs(body.velocity.X), 3f);
            bool flight = CompanionFallSafety.CanFly(state);
            int variants = flight ? 3 : 2;
            for (int variant = 0; variant < variants; variant++)
            {
                float up = variant == 0 ? state.JumpSpeed : variant == 1 ? state.JumpSpeed * .5f : Math.Max(state.JumpSpeed, 8f);
                float horizontal = variant == 2 ? Math.Max(speed, 4f) : speed;
                predictions++;
                var landing = CompanionFallSafety.Sweep(body, position,
                    new Vector2(direction * horizontal, -up * body.gravDir), false);
                if (!landing.Found) continue;
                // 能飞时空中可以自救，不要求落点本身安全。
                if (!flight && !CompanionFallSafety.LandingIsSafe(body, landing, position.Y)) continue;
                var feet = FeetOf(body, new Vector2(landing.X, landing.Y));
                // 跳回原地或没有更接近目标的跳法不生成，否则会变成在墙边原地起跳。
                if (Vector2.DistanceSquared(feet, origin) < 12f * 12f) continue;
                if (Score(feet, goal) >= Score(origin, goal)) continue;
                if (IsBlocked(origin, feet, now)) continue;
                Add(body, from, feet, variant == 2 ? CompanionRouteMove.Flight : CompanionRouteMove.Jump,
                    nodes[from].Cost + landing.Ticks * 1.2f + 3f, goal, ref best, ref bestScore);
            }
        }

        private void ExpandDrop(Player body, int from, Vector2 goal, uint now, ref int best, ref float bestScore)
        {
            var origin = nodes[from].Feet;
            var position = CompanionNativeContact.TopLeft(body, origin);
            var contact = CompanionNativeContact.PlatformContact.Native(body, true, false);
            float down = Math.Max(1f, body.gravity) * body.gravDir;
            predictions++;
            if (!CompanionNativeContact.TryMoveShape(body, body.width, body.height, position, new Vector2(0f, down), contact, false, out var step))
                return;
            if (step.Ground || (step.Position.Y - position.Y) * body.gravDir <= 0f) return;
            predictions++;
            var landing = CompanionFallSafety.Sweep(body, step.Position, Vector2.Zero, true);
            if (!CompanionFallSafety.LandingIsSafe(body, landing, step.Position.Y)) return;
            var dropped = FeetOf(body, new Vector2(step.Position.X, landing.Y));
            if (IsBlocked(origin, dropped, now)) return;
            Add(body, from, dropped, CompanionRouteMove.PlatformDrop, nodes[from].Cost + 5f, goal, ref best, ref bestScore);
        }

        private void Add(Player body, int parent, Vector2 feet, CompanionRouteMove move, float cost, Vector2 goal,
            ref int best, ref float bestScore)
        {
            if (Math.Abs(feet.X - nodes[0].Feet.X) > WindowTiles * 16f || Math.Abs(feet.Y - nodes[0].Feet.Y) > WindowTiles * 16f)
            {
                // 被窗口截断说明搜索没看完，不能当作"证明走不通"。
                windowLimited = true;
                return;
            }
            if (!visited.Add(Key(feet))) return;
            nodes.Add(new Node { Feet = feet, Cost = cost, Parent = parent, Move = move });
            open.Add(nodes.Count - 1);
            float score = Score(feet, goal);
            if (score < bestScore)
            {
                bestScore = score;
                best = nodes.Count - 1;
            }
        }

        private int TakeBest(Vector2 goal)
        {
            int best = -1;
            float bestValue = float.MaxValue;
            for (int i = 0; i < open.Count; i++)
            {
                var node = nodes[open[i]];
                float value = node.Cost + Score(node.Feet, goal);
                if (value < bestValue)
                {
                    bestValue = value;
                    best = open[i];
                }
            }
            return best;
        }

        private static Vector2 FeetOf(Player body, Vector2 topLeft) =>
            topLeft + new Vector2(body.width * .5f, body.gravDir < 0 ? 0f : body.height);

        private static float Score(Vector2 feet, Vector2 goal) =>
            (Math.Abs(goal.X - feet.X) + Math.Abs(goal.Y - feet.Y)) / 3f;

        private static bool Reached(Vector2 feet, Vector2 goal) =>
            Math.Abs(goal.X - feet.X) <= 24f && Math.Abs(goal.Y - feet.Y) <= 16f;

        private static long Key(Vector2 feet) =>
            ((long)(int)(feet.X / 8f) << 32) | (uint)(int)(feet.Y / 8f + 100000f);

        private static long EdgeKey(Vector2 from, Vector2 to) => Key(from) * 1000003L ^ Key(to);

        // 边两端的瓦片指纹：地形变了就作废这条失败记忆。
        private static int TerrainFingerprint(Vector2 from, Vector2 to)
        {
            int hash = 17;
            int x0 = (int)(Math.Min(from.X, to.X) / 16f) - 2, x1 = (int)(Math.Max(from.X, to.X) / 16f) + 2;
            int y0 = (int)(Math.Min(from.Y, to.Y) / 16f) - 2, y1 = (int)(Math.Max(from.Y, to.Y) / 16f) + 2;
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                {
                    if (Main.tile == null || x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY) continue;
                    Tile tile = Main.tile[x, y];
                    hash = hash * 31 + (tile == null ? 0 : (tile.active() ? tile.type * 7 + tile.slope() * 3 + (tile.halfBrick() ? 1 : 0) : 5));
                }
            return hash;
        }
    }
}
