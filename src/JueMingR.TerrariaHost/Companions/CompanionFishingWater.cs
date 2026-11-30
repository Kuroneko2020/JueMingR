using System;
using System.Collections.Generic;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // Candidate discovery is local to the fixed circle. A pond observation uses
    // the same horizontal row and continuous downward columns as vanilla.
    internal sealed class CompanionFishingWater
    {
        internal const int Radius = 320;
        internal const int ScanBudget = 160;

        internal readonly struct Entry
        {
            internal readonly Point Cell;
            internal readonly Vector2 Surface;
            internal readonly float Distance;

            internal Entry(Point cell, Vector2 surface, float distance)
            { Cell = cell; Surface = surface; Distance = distance; }
        }

        internal enum Result { Pending, Unknown, Ready }

        internal sealed class Pond
        {
            private int x, y, left, right, phase;
            private bool honey, lava;
            private int count;
            internal readonly int Row;
            internal bool Eligible => Count >= 75;
            internal int Count => honey ? (int)(count * 1.5) : count;
            internal int Liquid => lava ? 1 : honey ? 2 : 0;
            internal Rectangle SurfaceBounds => RectangleFromRow(left + 1, right);
            internal Rectangle ProofBounds { get; private set; }
            internal bool Contains(int tileX, int tileY) => SurfaceBounds.Contains(tileX, tileY);
            private Rectangle RectangleFromRow(int first, int end) => new Rectangle(first, Row, Math.Max(0, end - first), 1);

            internal Pond(Point start)
            { left = right = start.X; x = start.X; Row = y = start.Y; }

            internal Result Advance(ref int budget, Func<int, int, Tile> read) => Measure(ref budget, read,0);
            internal Result ReadSurface(ref int budget, Func<int, int, Tile> read) => Measure(ref budget, read, 0, surfaceOnly: true);

            // A stable cast only needs proof that the native minimum still
            // holds. Counting can stop at that proof; a failed check must
            // still exhaust the complete uncut pond, including its deep end.
            internal Result ValidateMinimum(ref int budget, Func<int, int, Tile> read,int minimum=75) => Measure(ref budget,read,minimum);

            private Result Measure(ref int budget, Func<int, int, Tile> read,int minimum, bool surfaceOnly = false)
            {
                while (budget > 0 && phase < 3)
                {
                    if (surfaceOnly && phase == 2) return Result.Ready;
                    budget--;
                    if (phase == 0 || phase == 1)
                    {
                        int column = phase == 0 ? left : right;
                        bool inRange = phase == 0 ? column > 10 : column < Main.maxTilesX - 10;
                        var tile = inRange ? Observe(column, Row, read) : null;
                        if (inRange && tile == null) return Result.Unknown;
                        if (inRange && MeasureTile(tile))
                        {
                            if (phase == 0) left--; else right++;
                        }
                        else if (++phase == 2) x = left;
                        continue;
                    }
                    var next = y < Main.maxTilesY - 10 ? Observe(x, y, read) : null;
                    if (next == null && y < Main.maxTilesY - 10) return Result.Unknown;
                    if (MeasureTile(next))
                    {
                        count++;
                        if (next.lava()) lava = true;
                        else if (next.honey()) honey = true;
                        y++;
                        if (minimum > 0 && Count >= minimum) return Result.Ready;
                    }
                    else
                    {
                        y = Row;
                        if (++x > right) phase = 3;
                    }
                }
                return phase == 3 || surfaceOnly && phase >= 2 ? Result.Ready : Result.Pending;
            }

            private Tile Observe(int column, int row, Func<int, int, Tile> read)
            {
                var tile = read(column, row);
                if (tile != null)
                    ProofBounds = ProofBounds.Width == 0 ? new Rectangle(column, row, 1, 1) :
                        Rectangle.Union(ProofBounds, new Rectangle(column, row, 1, 1));
                return tile;
            }
        }

        // The original horizontal pond measure proves water volume for one
        // entry row. A second row belongs to that pond only if there is
        // actual continuous liquid between the measured surfaces.
        internal sealed class PondLink
        {
            private readonly int firstRow, lastRow, end, liquid;
            private int x, y;
            internal bool Connected { get; private set; }

            internal PondLink(Pond from, Pond to)
            {
                firstRow = y = Math.Min(from.Row, to.Row);
                lastRow = Math.Max(from.Row, to.Row);
                x = Math.Max(from.SurfaceBounds.Left, to.SurfaceBounds.Left);
                end = Math.Min(from.SurfaceBounds.Right, to.SurfaceBounds.Right);
                liquid = from.Liquid;
                if (from.Liquid != to.Liquid) x = end;
                Connected = from.Row == to.Row && x < end;
            }

            internal Result Advance(ref int budget, Func<int, int, Tile> read)
            {
                while (budget > 0 && x < end && !Connected)
                {
                    budget--;
                    var tile = read(x, y);
                    if (tile == null) return Result.Unknown;
                    if (!MeasureTile(tile) || tile.liquidType() != liquid)
                    {
                        x++;
                        y = firstRow;
                    }
                    else if (++y > lastRow) Connected = true;
                }
                return Connected || x >= end ? Result.Ready : Result.Pending;
            }
        }

        private readonly int minX, maxX, maxY;
        private int x, y;
        private readonly List<Entry> entries = new List<Entry>();
        private Dictionary<Point, Queue<Point>> missingSections;
        private int sorted;
        internal IReadOnlyList<Entry> Entries => entries;
        internal int PublishedCount => sorted;
        internal bool HasGaps => missingSections?.Count > 0;
        internal Vector2 Center { get; }

        internal CompanionFishingWater(Vector2 center)
        {
            Center = center;
            minX = x = Math.Max(10, (int)((center.X - Radius) / 16));
            maxX = Math.Min(Main.maxTilesX - 11, (int)((center.X + Radius) / 16));
            y = Math.Max(11, (int)((center.Y - Radius) / 16));
            maxY = Math.Min(Main.maxTilesY - 11, (int)((center.Y + Radius) / 16));
        }

        internal Result Advance(ref int budget, Func<int, int, Tile> read) =>
            AdvanceAroundGaps(ref budget, read, null);

        internal Result AdvanceAroundGaps(ref int budget, Func<int, int, Tile> read, Action<Point> request)
        {
            Point? ready = null;
            if (missingSections != null)
                foreach (var dependency in missingSections.Keys)
                {
                    if (WorldTileKnowledge.CellKnown(dependency.X, dependency.Y)) ready = ready ?? dependency;
                    else request?.Invoke(dependency);
                }
            if (ready is Point section)
            {
                var pending = missingSections[section];
                while (pending.Count != 0 && budget >= 2)
                {
                    budget -= 2;
                    var cell = pending.Dequeue();
                    Survey(cell);
                }
                if (pending.Count == 0) missingSections.Remove(section);
            }
            while (y <= maxY && budget >= 2)
            {
                budget -= 2;
                if (!Survey(new Point(x, y))) return Result.Unknown;
                if (++x > maxX) { x = minX; y++; }
            }
            if (y <= maxY || ready.HasValue && budget < 2) return Result.Pending;
            entries.Sort(sorted, entries.Count - sorted, Comparer<Entry>.Create(CompareEntries));
            sorted = entries.Count;
            return Result.Ready;

            bool Survey(Point candidate)
            {
                float surfaceX = MathHelper.Clamp(Center.X, candidate.X * 16, candidate.X * 16 + 15.99f);
                float nearestY = MathHelper.Clamp(Center.Y, candidate.Y * 16, candidate.Y * 16 + 16);
                if (WithinCircle(Center, new Vector2(surfaceX, nearestY)))
                {
                    var tile = read(candidate.X, candidate.Y);
                    if (tile == null) return Defer(candidate, candidate);
                    if (MeasureTile(tile) && !tile.shimmer())
                    {
                        var above = read(candidate.X, candidate.Y - 1);
                        if (above == null) return Defer(candidate, new Point(candidate.X, candidate.Y - 1));
                        // A lower row with liquid above this column cannot
                        // supply a new water line reached by an ordinary cast.
                        if (!MeasureTile(above))
                        {
                            var surface = new Vector2(surfaceX, (candidate.Y + 1) * 16 - tile.liquid / 16);
                            if (WithinCircle(Center, surface))
                                entries.Add(new Entry(candidate, surface, Vector2.DistanceSquared(Center, surface)));
                        }
                    }
                }
                return true;
            }

            bool Defer(Point candidate, Point missing)
            {
                if (request == null || WorldTileKnowledge.CellKnown(missing.X, missing.Y)) return false;
                if (missingSections == null) missingSections = new Dictionary<Point, Queue<Point>>();
                var key = new Point(Netplay.GetSectionX(missing.X) * Main.sectionWidth, Netplay.GetSectionY(missing.Y) * Main.sectionHeight);
                if (!missingSections.TryGetValue(key, out var deferred))
                {
                    missingSections.Add(key, deferred = new Queue<Point>());
                    request(missing);
                }
                deferred.Enqueue(candidate);
                return true;
            }
        }

        private static int CompareEntries(Entry a, Entry b)
        {
            int order = a.Distance.CompareTo(b.Distance);
            if (order != 0) return order;
            order = a.Cell.Y.CompareTo(b.Cell.Y);
            return order != 0 ? order : a.Cell.X.CompareTo(b.Cell.X);
        }

        internal static bool MeasureTile(Tile tile) => tile != null && tile.liquid > 0 && !WorldGen.SolidTile(tile);
        internal static bool WithinCircle(Vector2 center, Vector2 point) => Vector2.DistanceSquared(center, point) <= Radius * Radius;
    }
}
