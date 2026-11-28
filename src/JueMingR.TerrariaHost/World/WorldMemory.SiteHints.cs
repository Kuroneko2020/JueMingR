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

        internal IReadOnlyList<SiteSeed> SiteSeeds(Point origin, int radius, int liquid, string biome, int ore = -1)
        {
            if (!Ready || !live.IndexLoaded) return Array.Empty<SiteSeed>();
            var session = live;
            long maxDistance = radius == 0 ? Int64.MaxValue : (long)radius * radius;
            int material = ore >= 0 ? ore : LiquidBase + liquid;
            bool anyOre = ore == TileID.Count;
            bool needsMaterial = liquid >= 0 || ore >= 0;
            var seeds = new List<SiteSeed>();
            foreach (var page in session.Pages.Values)
            {
                var bounds = Bounds(session, page.Id);
                if (DistanceSquared(NearestInside(origin, bounds), origin) > maxDistance) continue;
                bool biomeHint = IndexSuggestsBiome(page, biome);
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
                else if (!biomeHint) continue;
                // A chunk center is a navigation clue only. Old or unreceived
                // terrain can't donate an active liquid or biome predicate.
                if (DistanceSquared(sample, origin) > maxDistance) { sample = NearestInside(origin, bounds); hasSample = false; }
                seeds.Add(new SiteSeed(sample, bounds, page.ConfirmedUtc, session.VerifiedPages.Contains(page.Id), hasSample, biomeHint));
            }
            // A page's biome hint is only a coarse material count. It must
            // not displace a nearer current sample before the host can read it.
            return seeds.OrderBy(seed => !seed.Current || !seed.HasSample)
                .ThenBy(seed => DistanceSquared(seed.Point, origin)).ThenBy(seed => !seed.BiomeHint)
                .ThenBy(seed => seed.Point.Y).ThenBy(seed => seed.Point.X).Take(20).ToArray();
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
