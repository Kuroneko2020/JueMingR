using System;
using System.Collections.Generic;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // 近处绕路：在窗口内用原版碰撞试走法，找一条能更接近目标的落脚点序列。
    // 只在记忆里保留失败边，不落盘；每一步执行前仍由本能层用同一套接触判定复核。
    // 窗口外、长距离、钩爪/绳/轨道/坐骑/晶塔/开门都不在本步。
    internal sealed class CompanionRouteSearch
    {
        internal const int MaxExpansions = 160;
        internal const int MaxPredictions = 800;
        internal const int WindowTiles = 24;
        private const float Stride = 16f;

        private struct Node
        {
            internal Vector2 Feet;
            internal float Cost;
            internal int Parent;
        }

        private readonly List<Node> nodes = new List<Node>();
        private readonly List<int> open = new List<int>();
        private readonly HashSet<long> visited = new HashSet<long>();
        private int predictions;

        // 返回从当前脚下到目标（或窗口内最接近目标的落脚点）的落脚点序列；找不到任何进展时返回 false。
        internal bool TryFind(Player body, CompanionMobilitySnapshot state, Vector2 goal, out List<Vector2> path)
        {
            path = null;
            nodes.Clear();
            open.Clear();
            visited.Clear();
            predictions = 0;

            var start = CompanionNativeContact.Feet(body);
            nodes.Add(new Node { Feet = start, Cost = 0f, Parent = -1 });
            visited.Add(Key(start));
            open.Add(0);
            int best = 0;
            float bestScore = Score(start, goal);
            int expansions = 0;

            while (open.Count > 0 && expansions < MaxExpansions && predictions < MaxPredictions)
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
                if (Reached(node.Feet, goal)) { best = current; break; }

                for (int direction = -1; direction <= 1; direction += 2)
                    Expand(body, state, current, direction, goal, ref best, ref bestScore);
                ExpandDrop(body, state, current, goal, ref best, ref bestScore);
            }

            if (best == 0) return false;
            path = new List<Vector2>();
            for (int index = best; index >= 0; index = nodes[index].Parent) path.Add(nodes[index].Feet);
            path.Reverse();
            return path.Count > 1;
        }

        private void Expand(Player body, CompanionMobilitySnapshot state, int from, int direction, Vector2 goal,
            ref int best, ref float bestScore)
        {
            var origin = nodes[from].Feet;
            var position = CompanionNativeContact.TopLeft(body, origin);
            var contact = CompanionNativeContact.PlatformContact.Native(body, false, false);
            var move = new Vector2(direction * Stride, Math.Max(.05f, body.gravity) * body.gravDir);
            predictions++;
            if (!CompanionNativeContact.TryMoveShape(body, body.width, body.height, position, move, contact, true, out var step))
                return;
            if (step.Wall) return;
            if (step.Ground)
            {
                Add(body, from, FeetOf(body, step.Position), nodes[from].Cost + Stride / 3f, goal, ref best, ref bestScore);
                return;
            }
            // 走出边缘：落点必须摔不死。
            predictions++;
            var landing = CompanionFallSafety.Sweep(body, step.Position, Vector2.Zero, false);
            if (!CompanionFallSafety.LandingIsSafe(body, landing, step.Position.Y)) return;
            Add(body, from, FeetOf(body, new Vector2(step.Position.X, landing.Y)), nodes[from].Cost + 4f, goal, ref best, ref bestScore);
        }

        private void ExpandDrop(Player body, CompanionMobilitySnapshot state, int from, Vector2 goal,
            ref int best, ref float bestScore)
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
            Add(body, from, FeetOf(body, new Vector2(step.Position.X, landing.Y)), nodes[from].Cost + 5f, goal, ref best, ref bestScore);
        }

        private void Add(Player body, int parent, Vector2 feet, float cost, Vector2 goal, ref int best, ref float bestScore)
        {
            if (Math.Abs(feet.X - nodes[0].Feet.X) > WindowTiles * 16f || Math.Abs(feet.Y - nodes[0].Feet.Y) > WindowTiles * 16f) return;
            long key = Key(feet);
            if (!visited.Add(key)) return;
            nodes.Add(new Node { Feet = feet, Cost = cost, Parent = parent });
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
    }
}
