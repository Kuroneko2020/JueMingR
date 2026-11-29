using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal static class CompanionNavigationFacilities
    {
        private const int ActiveLinks = 12;

        internal static bool HasNearbyTrack(Vector2 feet, NavigationBudget budget)
        {
            var tile = feet.ToTileCoordinates();
            for (int y = tile.Y - 4; y <= tile.Y; y++)
                for (int x = tile.X - 1; x <= tile.X + 1; x++)
                {
                    if (!budget.TryTiles()) return false;
                    if (CompanionNativeContact.Loaded(x, y) && Main.tile[x, y].nactive() &&
                        Main.tile[x, y].type == TileID.MinecartTrack) return true;
                }
            return false;
        }

        internal static Point? Collect(Player body, CompanionMobilitySnapshot state, Vector2 feet, Vector2 target,
            NavigationWorld world, NavigationBudget budget, List<NavigationTransition> links)
        {
            float distance = Vector2.DistanceSquared(feet, target);
            if (distance < 160f * 160f || state.Controlled) return null;
            Point? pylon = CompanionMobilityGeometry.ReadPylonLinks(body, feet, target, budget, links);
            Point? portal = CompanionMobilityGeometry.ReadPortalLinks(body, feet, target, budget, links);
            CompanionMobilityWiring.ReadLinks(body, feet, target, world, budget, links);

            if (body.gravDir >= 0 && state.CanUseRod && state.RodSlot >= 0 && distance <= 500f * 500f &&
                budget.TryTiles(256))
            {
                var pose = CompanionNativeContact.TopLeft(body, target);
                if (CompanionNativeContact.Supported(body, pose) && CompanionMobilityGeometry.RodAim(body, target, false, out _))
                    links.Add(new NavigationTransition(NavigationAction.Facility, feet, target,
                        irreversible: true, detail: NavigationTraversalDetail.Rod));
            }
            if (links.Count > ActiveLinks)
            {
                links.Sort((a, b) => ConnectionDistance(feet, target, a).CompareTo(ConnectionDistance(feet, target, b)));
                links.RemoveRange(ActiveLinks, links.Count - ActiveLinks);
            }
            return pylon ?? portal;
        }

        private static float ConnectionDistance(Vector2 feet, Vector2 target, NavigationTransition edge) =>
            Vector2.Distance(feet, edge.From) + Vector2.Distance(edge.To, target);

        internal static bool PotentialConnection(Vector2 feet, Vector2 target, Vector2 inlet, Vector2 outlet)
        {
            // Lower-bound comparison only. A positively oriented connection
            // can be useful even when its exit is many screens from the goal.
            float portal = Vector2.Distance(inlet, outlet);
            return Vector2.Distance(feet, inlet) + Vector2.Distance(outlet, target) <=
                Vector2.Distance(feet, target) + Math.Min(192f, portal * .35f) &&
                Vector2.Distance(outlet, target) + Math.Min(48f, portal * .2f) < Vector2.Distance(inlet, target);
        }
    }
}
