using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // Never trade a usable perch for a survivable fall while the ordinary
        // pass can still make progress. Reuse its cursor and budget. Only a
        // dry pass gets one cleanup attempt on that exact tile. Progress
        // reopens ordinary planning, never blanket permission on the next floor.
        private bool RetryDeferredFooting(Actor actor, BlueprintWork state, long progress)
        {
            var order = state.Order;
            if (order.Site.Red == null) return false;
            var deferred = order.DeferredFooting;
            order.DeferredFooting = null;
            if (order.Changed || order.LastProgress >= 0 && progress > order.LastProgress)
            {
                order.FinishingFooting = null;
                return false;
            }
            if (!deferred.HasValue || order.FinishingFooting.HasValue || state.HasUnconfirmedWork ||
                (order.Gaps & (ConstructionGap.Unknown | ConstructionGap.Busy)) != 0) return false;
            if (order.Exit?.Landed != true && TryLeaveFooting(actor,state)) return true;
            order.FinishingFooting = deferred;
            order.Span = order.Column = order.Layer = order.Excluded = 0;
            order.Gaps = ConstructionGap.None;
            order.Verifying = null;
            return true;
        }

        // The proposed solid must stay entirely on the far side of the
        // reserved lane, including its vertical takeoff. A stand above the
        // whole structure can leave either way without crossing the new tile.
        private bool KeepsBuildExit(Actor actor,BlueprintWork state,WorldUse work,Vector2 feet)
        {
            var box = BuildBody(actor.Body,feet);
            var target = WorkPixels(work);
            if (box.Intersects(target)) return false;
            if (Main.tileSolidTop[work.Selected.createTile]) return true;
            if (box.Bottom <= state.Y*16)
                return OpenBuildLane(actor,box,-1,0) || OpenBuildLane(actor,box,1,0);
            int left = state.X*16, right = (state.X+state.View.Width)*16;
            if (target.Left >= box.Right && OpenBuildLane(actor,box,-1,Math.Max(0,box.Right-left),target.Center.X) ||
                target.Right <= box.Left && OpenBuildLane(actor,box,1,Math.Max(0,right-box.Left),target.Center.X)) return true;
            int rise=box.Bottom-state.Y*16;
            return target.Top>=box.Bottom && rise<=16*CompanionNavigator.ConstructionRise(actor.Body,actor.Mobility) &&
                CompanionMobilityGeometry.TransportSpace(new Vector2(box.X,box.Y-rise),box.Width,box.Height+rise);
        }

        // Crossing a projection boundary does not prove egress. A low tunnel
        // can stay clear for several body lengths yet end in a solid wall.
        private bool OpenBuildLane(Actor actor,Rectangle box,int side,int toEdge,int? barrier=null)
        {
            var body = actor.Body;
            int distance = Math.Min(16*16,toEdge+box.Width+box.Height);
            var origin = new Vector2(box.X,box.Y);
            var start = origin + new Vector2(side < 0 ? -distance : 0,0);
            if (CompanionMobilityGeometry.TransportSpace(start,box.Width+distance,box.Height))
                return !ClosedBuildPocket(box,side,barrier ?? box.Center.X);
            if (body.gravDir != 1) return false;
            int rise = Math.Min(12,CompanionNavigator.ConstructionRise(body,actor.Mobility));
            for (int y=1;y<=rise;y++)
            {
                var up = new Vector2(0,16*y);
                if (!CompanionMobilityGeometry.TransportSpace(origin-up,box.Width,16)) break;
                if (CompanionMobilityGeometry.TransportSpace(start-up,box.Width+distance,box.Height)) return true;
            }
            return false;
        }

        // Only trace a low, bounded corridor. In the open the first missing
        // ceiling ends the probe. Keep the same body width when considering
        // an opening above or below: a one-tile notch cannot admit a player.
        private bool ClosedBuildPocket(Rectangle box,int side,int barrier)
        {
            int ceiling = box.Top/16-1, floor = (box.Bottom+15)/16;
            int start = (side < 0 ? box.Right-1 : box.Left)/16;
            int opening = (box.Width+15)/16, above=0, below=0;
            for (int i=0;i<32;i++)
            {
                int x = start + i*side;
                byte top = CompanionRouteGrid.Classify(x,ceiling);
                byte bottom = CompanionRouteGrid.Classify(x,floor);
                if (top==CompanionRouteGrid.Unknown || bottom==CompanionRouteGrid.Unknown) return true;
                above = top==CompanionRouteGrid.Solid ? 0 : above+1;
                below = bottom==CompanionRouteGrid.Solid ? 0 : below+1;
                if (above>=opening || below>=opening) return false;
                for (int y=ceiling+1;y<floor;y++)
                {
                    byte cell = CompanionRouteGrid.Classify(x,y);
                    if (cell==CompanionRouteGrid.Unknown || cell==CompanionRouteGrid.Solid ||
                        CompanionZones.Current.Has(x,y,ZoneKind.Move)) return true;
                }
            }
            // An uninterrupted low passage at the limit is inconclusive.
            // Prefer keeping a currently open passage to a nearby owner.
            // Someone elsewhere or behind a wall cannot decide this lane.
            if (owner==null || !owner.active || owner.dead || Math.Abs(owner.Bottom.Y-box.Bottom)>=16 ||
                Math.Abs(owner.Center.X-box.Center.X)>16*10 || (owner.Center.X-barrier)*side>=0) return false;
            int left=Math.Min(box.Left,owner.Hitbox.Left), right=Math.Max(box.Right,owner.Hitbox.Right);
            return CompanionMobilityGeometry.TransportSpace(new Vector2(left,box.Y),right-left,box.Height);
        }
    }
}
