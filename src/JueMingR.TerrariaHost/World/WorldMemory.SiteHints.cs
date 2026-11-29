using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.World
{
    internal sealed partial class WorldMemory
    {
        internal readonly struct SiteSeed
        {
            internal readonly Point Point;
            internal readonly Rectangle Bounds;
            internal readonly long ObservedAt;
            internal readonly bool Current, HasSample, BiomeHint;
            internal SiteSeed(Point point, Rectangle bounds, long observedAt, bool current, bool sample, bool biomeHint)
            { Point = point; Bounds = bounds; ObservedAt = observedAt; Current = current; HasSample = sample; BiomeHint = biomeHint; }
        }

        internal string SiteCoverage
        {
            get
            {
                if (!Ready || !live.IndexLoaded) return "全图索引准备中，以下只有当前局部现场。";
                return (live.CompleteSource ? "本地已索引 " : "联机已同步并索引 ") + live.KnownCells + "/" +
                    (live.Width * live.Height) + " 格。";
            }
        }

        private const int SitePageHistory = 2048;
        private sealed partial class Session
        {
            internal long SitePageSequence, SiteCatalogSequence;
            internal readonly int[] ChangedSitePages = new int[SitePageHistory];
            internal readonly Dictionary<int, long> SitePageVersions = new Dictionary<int, long>();

            internal void PublishSitePage(int page)
            {
                long sequence = ++SitePageSequence;
                ChangedSitePages[(int)(sequence % SitePageHistory)] = page;
                SitePageVersions[page] = sequence;
            }
        }

        internal long SitePageVersion => live?.SitePageSequence ?? 0;

        internal int SiteTerrainRevision(Rectangle rectangle)
        {
            if (!Ready || rectangle.Width <= 0 || rectangle.Height <= 0) return 0;
            var area = Rectangle.Intersect(rectangle, new Rectangle(0, 0, live.Width, live.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;
            int latest = 0;
            for (int row = area.Top / Side; row <= (area.Bottom - 1) / Side; row++)
                for (int column = area.Left / Side; column <= (area.Right - 1) / Side; column++)
                    latest = Math.Max(latest, Version(live, row * live.Columns + column));
            return latest;
        }

        // A blocked goal can listen for its own material near its admitted
        // reference without waking on each unrelated index publish.
        internal bool ReadRelevantSiteEvidence(ref long cursor, Point origin, int radius, int liquid, int ore)
        {
            var session = live;
            if (!Ready || session == null || session.SitePageSequence <= cursor) return false;
            cursor = Math.Max(cursor, session.SitePageSequence - SitePageHistory);
            long maximum = radius <= 0 ? Int64.MaxValue : (long)radius * radius;
            int material = ore >= 0 ? ore : LiquidBase + liquid;
            bool related = false;
            for (int budget = 64; budget > 0 && cursor < session.SitePageSequence; budget--)
            {
                var id = session.ChangedSitePages[(int)(++cursor % SitePageHistory)];
                if (DistanceSquared(NearestInside(origin, Bounds(session, id)), origin) > maximum ||
                    !session.VerifiedPages.Contains(id) || !session.Pages.TryGetValue(id, out var page)) continue;
                related |= ore == TileID.Count ?
                    page.Counts.Keys.Any(key => key >= 0 && key < TileID.Count && TileID.Sets.Ore[key]) :
                    liquid < 0 && ore < 0 || page.Counts.ContainsKey(material);
            }
            return related;
        }

        internal sealed class SiteSearchCursor
        {
            internal IEnumerator<int> Initial;
            internal IEnumerator<Place> Catalog;
            internal readonly Dictionary<int, long> ReadVersions = new Dictionary<int, long>();
            internal readonly HashSet<int> Unverified = new HashSet<int>();
            internal long ChangeSequence, CatalogSequence = -1;
            internal bool Started, Scanning, WaitingForIndex;
        }

        internal bool HasSiteSearchWork(SiteSearchCursor cursor) => Ready &&
            (live.IndexLoaded && (!cursor.Started || cursor.Scanning || cursor.ChangeSequence != live.SitePageSequence) ||
            live.Saved != null && (cursor.Catalog != null || cursor.CatalogSequence != live.SiteCatalogSequence));

        internal IReadOnlyList<SiteSeed> SiteSeeds(Point origin, int radius, int liquid, string biome, int ore = -1)
            => ReadSiteSeeds(new SiteSearchCursor(), origin, radius, liquid, biome, ore, 192);

        internal IReadOnlyList<SiteSeed> ReadSiteSeeds(SiteSearchCursor cursor, Point origin, int radius, int liquid,
            string biome, int ore, int budget = 64)
        {
            if (!Ready || !live.IndexLoaded)
            {
                cursor.WaitingForIndex = true;
                return Array.Empty<SiteSeed>();
            }
            var session = live;
            long maxDistance = radius == 0 ? Int64.MaxValue : (long)radius * radius;
            int material = ore >= 0 ? ore : LiquidBase + liquid;
            bool anyOre = ore == TileID.Count;
            bool needsMaterial = liquid >= 0 || ore >= 0;
            var seeds = new List<SiteSeed>();
            if (!cursor.Started || session.SitePageSequence - cursor.ChangeSequence >= SitePageHistory)
            {
                // If this task was dormant past the finite journal, restart
                // only the cursor. Previously read page versions still suppress
                // work and the task retains its resource and route witnesses.
                cursor.Initial = SitePageOrder(session, origin, radius).GetEnumerator();
                cursor.ChangeSequence = session.SitePageSequence;
                cursor.Started = true;
            }
            while (budget-- > 0 && NextPageId(out int id))
            {
                var bounds = Bounds(session, id);
                if (DistanceSquared(NearestInside(origin, bounds), origin) > maxDistance) continue;
                bool verified = session.VerifiedPages.Contains(id);
                if (verified) cursor.Unverified.Remove(id); else cursor.Unverified.Add(id);
                if (!session.Pages.TryGetValue(id, out var page)) continue;
                session.SitePageVersions.TryGetValue(id, out long version);
                if (cursor.ReadVersions.TryGetValue(id, out long read) && read == version) continue;
                cursor.ReadVersions[id] = version;
                Point sample = bounds.Center;
                bool hasSample = false;
                if (anyOre)
                {
                    long nearest = maxDistance;
                    foreach (var entry in page.Samples)
                    {
                        if (entry.Key < 0 || entry.Key >= TileID.Count || !TileID.Sets.Ore[entry.Key]) continue;
                        long distance = DistanceSquared(entry.Value, origin);
                        if (distance > nearest || hasSample && distance == nearest &&
                            (entry.Value.Y > sample.Y || entry.Value.Y == sample.Y && entry.Value.X >= sample.X)) continue;
                        sample = entry.Value;
                        nearest = distance;
                        hasSample = true;
                    }
                    if (!hasSample && !page.Counts.Keys.Any(key => key >= 0 && key < TileID.Count && TileID.Sets.Ore[key])) continue;
                }
                else if (needsMaterial)
                {
                    if (!page.Counts.ContainsKey(material)) continue;
                    if (page.Samples.TryGetValue(material, out var observed)) { sample = observed; hasSample = true; }
                }
                // A chunk center is a navigation clue only. Old or unreceived
                // terrain can't donate an active liquid or biome predicate.
                if (DistanceSquared(sample, origin) > maxDistance) { sample = NearestInside(origin, bounds); hasSample = false; }
                seeds.Add(new SiteSeed(sample, bounds, page.ConfirmedUtc, verified, hasSample, IndexSuggestsBiome(page, biome)));
            }
            cursor.Scanning = cursor.Initial != null || cursor.ChangeSequence < session.SitePageSequence;
            cursor.WaitingForIndex = cursor.Unverified.Count != 0;
            return seeds;

            bool NextPageId(out int id)
            {
                // Finish the bounded initial spatial pass before processing
                // later publishes. Each publish supplies only the changed page.
                if (cursor.Initial != null)
                {
                    if (cursor.Initial.MoveNext()) { id = cursor.Initial.Current; return true; }
                    cursor.Initial.Dispose();
                    cursor.Initial = null;
                }
                if (cursor.ChangeSequence < session.SitePageSequence)
                {
                    id = session.ChangedSitePages[(int)(++cursor.ChangeSequence % SitePageHistory)];
                    return true;
                }
                id = -1;
                return false;
            }
        }

        private static IEnumerable<int> SitePageOrder(Session session, Point origin, int radius)
        {
            int x = origin.X / Side, y = origin.Y / Side;
            int span = Math.Max(Math.Max(x, session.Columns - x - 1), Math.Max(y, session.Rows - y - 1));
            if (radius > 0) span = Math.Min(span, radius / Side + 1);
            yield return y * session.Columns + x;
            for (int ring = 1; ring <= span; ring++)
            {
                int left = Math.Max(0, x - ring), right = Math.Min(session.Columns - 1, x + ring);
                int top = y - ring, bottom = y + ring;
                for (int col = left; col <= right; col++)
                {
                    if (top >= 0) yield return top * session.Columns + col;
                    if (bottom < session.Rows) yield return bottom * session.Columns + col;
                }
                top = Math.Max(0, top + 1);
                bottom = Math.Min(session.Rows - 1, bottom - 1);
                for (int row = top; row <= bottom; row++)
                {
                    if (x - ring >= 0) yield return row * session.Columns + x - ring;
                    if (x + ring < session.Columns) yield return row * session.Columns + x + ring;
                }
            }
        }

        private static bool IndexSuggestsBiome(MaterialPage page, string biome)
        {
            // Chunk materials are clues to a biome. Player.SceneMetrics
            // remains the only authority at the companion's actual location.
            switch (biome)
            {
                case "desert": return Sum(TileID.Sand, TileID.Ebonsand, TileID.Pearlsand, TileID.Crimsand, TileID.HardenedSand, TileID.Sandstone) >= 28;
                case "jungle": return Sum(TileID.JungleGrass, TileID.JunglePlants, TileID.JunglePlants2) >= 8;
                case "snow": return Sum(TileID.SnowBlock, TileID.IceBlock, TileID.CorruptIce, TileID.HallowedIce, TileID.FleshIce) >= 28;
                case "mushroom": return Sum(TileID.MushroomGrass, TileID.MushroomPlants) >= 8;
                case "corruption": return Sum(TileID.CorruptGrass, TileID.Ebonstone, TileID.Ebonsand) >= 16;
                case "crimson": return Sum(TileID.CrimsonGrass, TileID.Crimstone, TileID.Crimsand) >= 16;
                case "hallow": return Sum(TileID.HallowedGrass, TileID.Pearlstone, TileID.Pearlsand) >= 16;
                case "temple": return page.Temple.HasValue;
                case "shimmer": return page.Counts.ContainsKey(LiquidBase + 3);
                case null: return true;
                default: return false;
            }
            int Sum(params int[] keys) => keys.Sum(key => page.Counts.TryGetValue(key, out int count) ? count : 0);
        }
    }
}
