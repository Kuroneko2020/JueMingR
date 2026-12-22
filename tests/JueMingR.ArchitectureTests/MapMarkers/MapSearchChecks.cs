using System;
using System.Collections.Generic;
using JueMingR.Features.Exploration;

namespace JueMingR.ArchitectureTests
{
    internal static class MapSearchChecks
    {
        // Pure synthetic lookup values, no native map or visibility claims.
        private sealed class Grid : IMapSearchSource
        {
            internal readonly int[,] Data;
            internal int Reads;
            internal Grid(int w, int h) { Data = new int[w, h]; }
            public int Candidate(int x, int y) { Reads++; return Data[x, y]; }
            public bool SameResource(int x, int y, int type) => Candidate(x, y) == type;
            public MapSearchTarget Resolve(int x, int y, int lookup, out int resource, out string name)
            {
                resource = lookup; name = "Ore"; return null;
            }

            internal MapSearchTarget[] Find(float x, float y, int budget)
            {
                var scan = new MapSearchScan(this, 0, 0, Data.GetLength(0), Data.GetLength(1), x, y);
                bool done;
                do
                {
                    int before = Reads;
                    done = scan.Advance(budget, long.MaxValue);
                    Require(Reads - before <= scan.Work && scan.Work <= budget + 496, "bounded group work");
                } while (!done);
                return scan.Results();
            }
        }

        internal static void Run()
        {
            foreach (int budget in new[] { 1, 17, 128, 4096 })
            {
                foreach (int length in new[] { 89, 90, 149, 150 })
                {
                    var grid = new Grid(length + 1, 1);
                    for (int x = 1; x <= length; x++) grid.Data[x, 0] = 1;
                    var result = grid.Find(0.5f, 0.5f, budget);
                    Require(result.Length == (length == 89 ? 1 : length == 150 ? 3 : 2), "threshold or clipped fragment");
                    for (int i = 0; i < result.Length; i++)
                    {
                        var cells = result[i].Members;
                        Require(cells.Length == (length == 89 ? 89 : 30), "real member count");
                        for (int j = 0; j < cells.Length; j++) Require(cells[j].X == 1 + i * 60 + j, "30-tile exclusion");
                    }
                }
                var dense = new Grid(9, 10);
                for (int x = 0; x < 9; x++) for (int y = 0; y < 10; y++) dense.Data[x, y] = 1;
                var group = dense.Find(4, 5, budget);
                Require(group.Length == 1 && group[0].Members.Length == 30, "compact region does not fill three slots");

                var mixed = new Grid(9, 256);
                mixed.Data[4, 198] = 1;
                mixed.Data[3, 130] = mixed.Data[2, 131] = mixed.Data[2, 132] = 1;
                mixed.Data[3, 131] = 2;
                var found = mixed.Find(4.5f, 129.5f, budget);
                Require(found.Length == 3 && found[0].Y == 130.5f && found[1].Y == 131.5f &&
                    found[2].Members.Length == 2, "reinsert distant hit, preserve diagonal and cross-type boundaries");
            }

            var curve = new[] { new MapSearchCell(23, 5), new MapSearchCell(20, 5), new MapSearchCell(21, 5) };
            var target = new MapSearchTarget("A", 6, curve);
            Require(target.Nearest(5.5f, 5.5f, out float near, out _) == 225 && near == 20.5f, "nearest member boundary");
            Require(target.Same(new MapSearchTarget("B", 6, new[] { curve[2], curve[0], curve[1] })), "seed-independent identity");
            Require(!target.Same(new MapSearchTarget("A", 7, curve)), "distinct resource identity");
            CompareSmallMaps();
        }

        // Independent exhaustive reference: only small connected components
        // are possible. Collect all, then globally sort by nearest member.
        private static void CompareSmallMaps()
        {
            var random = new Random(243);
            for (int trial = 0; trial < 80; trial++)
            {
                var grid = new Grid(9, 9);
                for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++) grid.Data[x, y] = random.Next(4);
                float px = random.Next(22) / 2f, py = random.Next(22) / 2f;
                var seen = new bool[81];
                var ordered = new SortedDictionary<double, int[]>();
                for (int start = 0; start < 81; start++)
                {
                    int type = grid.Data[start / 9, start % 9];
                    if (type == 0 || seen[start]) continue;
                    var members = new List<int> { start };
                    seen[start] = true;
                    double best = double.MaxValue;
                    for (int j = 0; j < members.Count; j++)
                    {
                        int p = members[j];
                        double dx = p / 9 + 0.5 - px, dy = p % 9 + 0.5 - py;
                        best = Math.Min(best, (dx * dx + dy * dy) * 1024 + p);
                        for (int q = 0; q < 81; q++)
                        {
                            if (seen[q] || Math.Abs(q / 9 - p / 9) + Math.Abs(q % 9 - p % 9) != 1 ||
                                grid.Data[q / 9, q % 9] != type) continue;
                            seen[q] = true; members.Add(q);
                        }
                    }
                    members.Sort(); ordered.Add(best, members.ToArray());
                }
                var got = grid.Find(px, py, trial + 1);
                Require(got.Length == Math.Min(3, ordered.Count), "exhaustive result count");
                int i = 0;
                foreach (int[] expected in ordered.Values)
                {
                    if (i == 3) break;
                    var cells = got[i++].Members;
                    Require(cells.Length == expected.Length, "exhaustive component size");
                    for (int j = 0; j < expected.Length; j++) Require(cells[j].X * 9 + cells[j].Y == expected[j], "exhaustive rank");
                }
            }
        }

        private static void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("Map search: " + what);
        }
    }
}
