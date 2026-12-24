using System;
using System.Collections.Generic;
using JueMingR.TerrariaHost.Blueprint;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // Choose the open edge once per sweep, after recall. A floor near
        // the actor's height beats a nearer wall. This is a direction and a
        // preferred stand, never evidence of arrival or permission to place.
        private void ChooseBuildEdge(Actor actor, BlueprintWork state)
        {
            var order = state.Order;
            var body = actor.Body;
            var feet = CompanionNativeContact.Feet(body);
            int floor = (int)Math.Round(feet.Y/16);
            int first = feet.X < (state.X + state.View.Width*.5f)*16 ? -1 : 1;
            order.Side = first;
            order.Bank = null;
            ActorTileReach(body).GetRanges(out _,out int reach);
            order.Rows = Math.Max(1,reach + (body.height+15)/16 + body.blockRange);
            var search = new ArrivalSearch();
            for (int n=0;n<=16 && !order.Bank.HasValue;n++)
                for (int i=0;i<2;i++)
                {
                    int side = i==0 ? first : -first;
                    int row = floor + ((n&1)==0 ? n/2 : -(n+1)/2);
                    int column = side < 0 ? state.X-2 : state.X+state.View.Width+1;
                    var support = new Point(column,row-(body.gravDir < 0 ? 1 : 0));
                    if (WorldGen.InWorld(column,row,5) &&
                        TryFooting(body,actor.Mobility.Observed,search,support,out var stand,out _) &&
                        !CompanionZoneMotion.AtFeet(body,stand) &&
                        CompanionMobilityGeometry.TransportSpace(CompanionNativeContact.TopLeft(body,stand),body.width,body.height) &&
                        OpenBuildLane(actor,BuildBody(body,stand),side,0))
                    {
                        order.Side = side;
                        order.Bank = stand.ToTileCoordinates();
                        break;
                    }
                }
            state.PageX = order.Side < 0 ? (state.View.Width-1)/64*64 : 0;
        }

        private static bool ConstructionPlacement(WorldUse work) =>
            work.Operation == "place_tile" || work.Operation == "place_wall";

        private static Rectangle WorkPixels(WorldUse work)
        {
            var box = work.Placement ?? new Rectangle(work.Point.X,work.Point.Y,1,1);
            return new Rectangle(box.X*16,box.Y*16,box.Width*16,box.Height*16);
        }

        // Check attachment before requesting a trip, and recheck the moving
        // entities at the real hand. Our own body is a reason to move, not
        // to wait for another builder or to consume a native attempt.
        private static ConstructionGap PlacementGap(Player body,BlueprintWork state,WorldUse work)
        {
            if (!ConstructionPlacement(work)) return ConstructionGap.None;
            var p = work.Point;
            if (!work.Placement.HasValue && !state.Owner.CompanionAttachment(p.X,p.Y,work.Selected,work.Operation=="place_wall"))
                return ConstructionGap.Shape;
            if (work.Operation == "place_tile" && !work.Placement.HasValue &&
                !body.Hitbox.Intersects(WorkPixels(work)) && HostBlueprint.OrdinaryPlacementOccupied(p.X,p.Y,work.Selected))
                return ConstructionGap.Occupied;
            return ConstructionGap.None;
        }

        private static Rectangle BuildBody(Player body,Vector2 feet)
        {
            var top = CompanionNativeContact.TopLeft(body,feet);
            return new Rectangle((int)top.X,(int)top.Y,body.width,body.height);
        }

        // The proposed solid must stay entirely on the far side of the
        // reserved lane, including its vertical takeoff. A stand above the
        // whole structure can leave either way without crossing the new tile.
        private static bool KeepsBuildExit(Actor actor,BlueprintWork state,WorldUse work,Vector2 feet)
        {
            var box = BuildBody(actor.Body,feet);
            var target = WorkPixels(work);
            if (box.Intersects(target)) return false;
            if (Main.tileSolidTop[work.Selected.createTile]) return true;
            if (box.Bottom <= state.Y*16)
                return OpenBuildLane(actor,box,-1,0) || OpenBuildLane(actor,box,1,0);
            int left = state.X*16, right = (state.X+state.View.Width)*16;
            int side = box.Right <= left ? -1 : box.Left >= right ? 1 : state.Order.Side;
            if (side < 0 ? target.Left < box.Right : target.Right > box.Left) return false;
            return OpenBuildLane(actor,box,side,Math.Max(0,side < 0 ? box.Right-left : right-box.Left));
        }

        // Crossing a projection boundary does not prove egress. In a low
        // tunnel the edge itself can be the only door out of a blind pocket.
        // Require room to move on past it or rise over the lip. This is a
        // local clearance probe; equipment use and arrival belong to navigation.
        private static bool OpenBuildLane(Actor actor,Rectangle box,int side,int toEdge)
        {
            var body = actor.Body;
            int distance = Math.Min(16*16,toEdge+box.Width+box.Height);
            var origin = new Vector2(box.X,box.Y);
            var start = origin + new Vector2(side < 0 ? -distance : 0,0);
            if (CompanionMobilityGeometry.TransportSpace(start,box.Width+distance,box.Height)) return true;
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

        // A fixed stand's tolerance and a tile's interaction rectangle are
        // different. Filter offered feet using the worker's body and reach,
        // then always use the native range check on the actual arrival.
        private bool ConstructionStance(Actor actor,BlueprintWork state,WorldUse work,Vector2 feet,bool candidate)
        {
            var body = actor.Body;
            if (candidate)
            {
                var top = CompanionNativeContact.TopLeft(body,feet);
                ActorTileReach(body).GetRanges(out int rx,out int ry);
                int boost = ConstructionReach(body,work.Selected,work.Operation);
                if (CompanionZoneMotion.AtFeet(body,feet) ||
                    work.Point.X < (int)(top.X/16)-rx-boost || work.Point.X >= Math.Ceiling((top.X+body.width)/16)+rx+boost ||
                    work.Point.Y < (int)(top.Y/16)-ry-boost || work.Point.Y >= Math.Ceiling((top.Y+body.height)/16)+ry+boost)
                    return false;
            }
            if (work.Removal != null && work.Operation=="mine") return !UnderFoot(work.Removal.Bounds,body,feet);
            if (!ConstructionPlacement(work)) return true;
            if (state.Order.Refused != null && state.Order.Refused.TryGetValue((work.Point,work.Operation),out var prior) &&
                prior.Type == work.Selected.type && prior.Feet == feet.ToTileCoordinates()) return false;
            return work.Operation != "place_tile" || !Main.tileSolid[work.Selected.createTile] ||
                KeepsBuildExit(actor,state,work,feet);
        }

        private ArrivalSearch ConstructionApproach(Actor actor,BlueprintWork state,WorldUse work)
        {
            var body = actor.Body;
            ActorTileReach(body).GetRanges(out int rx,out int ry);
            int boost = ConstructionReach(body,work.Selected,work.Operation);
            int radius = Math.Max(1,rx+boost+1);
            var area = new ArrivalSearch { X=work.Point.X,Y=work.Point.Y,HorizontalRadius=radius,
                VerticalRadius=Math.Max(1,ry+boost+(body.height+15)/16) };
            var order = state.Order;
            if (order.Site.Blue != null)
            {
                // The last tile of nominal reach can rely on a two-pixel
                // overlap. Inside the site leave one tile for braking drift
                // so the whole column stays in reach as the body settles.
                area.PreferredFooting = order.Bank is Point bank && Math.Abs(bank.X-work.Point.X) <= radius
                    ? bank : new Point(work.Point.X + order.Side*Math.Max(1,radius-1),
                        (int)Math.Round(CompanionNativeContact.Feet(body).Y/16));
            }
            else if (order.Exit != null) area.PreferredFooting = order.Exit.Landing.ToTileCoordinates();
            return area;
        }

        // This runs only after the native hand has released. Return true
        // solely when the current trip still owns this cell and deadline.
        private bool RecoverConstructionHand(Actor actor,BlueprintWork state)
        {
            var order = state.Order;
            var work = state.Work;
            var body = actor.Body;
            var feet = CompanionNativeContact.Feet(body);
            if (state.Result.Reason == "placement-refused")
            {
                var key = (work.Point,work.Operation);
                if (order.Refused == null) order.Refused = new Dictionary<(Point,string),(int,Point,bool)>();
                bool tried = order.Refused.TryGetValue(key,out var old) && old.Type == work.Hand.Type;
                order.Refused[key] = (work.Hand.Type,feet.ToTileCoordinates(),tried);
                if (tried) SkipConstructionLayer(state,ConstructionGap.Refused);
                return false;
            }
            if (!work.Hand.Submitted && ConstructionPlacement(work) && work.Selected.type == work.Hand.Type &&
                CompanionNativeContact.Loaded(work.Point.X,work.Point.Y))
            {
                // Braking or knockback can invalidate a stand before use.
                // Sealing the next column may put this one out of reach.
                if (Main.GameUpdateCount-(work.AdvancedAt ?? work.Started.Value) < 300 &&
                    (!body.IsInTileInteractionRange(work.Point.X,work.Point.Y,ActorTileReach(body),
                         ConstructionReach(body,work.Selected,work.Operation)) ||
                     !ConstructionStance(actor,state,work,feet,false)))
                {
                    work.Hand = null;
                    state.Result = null;
                    SetTaskTravel(actor,null);
                    return true;
                }
                var gap = WorldTargetCurrent(work.Before,new TileFact(Main.tile[work.Point.X,work.Point.Y]),work.Operation)
                    ? PlacementGap(body,state,work) : ConstructionGap.None;
                SkipConstructionLayer(state,gap);
            }
            else SkipConstructionLayer(state,ConstructionGap.Reach);
            return false;
        }

        // One index belongs to the current page only. A moving NPC can
        // vacate the deep face while the next block goes in. Revisit it
        // within two adjacent columns before retreating out of reach.
        private static void RevisitReleasedCell(BlueprintWork state)
        {
            var order = state.Order;
            if (order.OccupiedAt < 0 || state.Index <= order.OccupiedAt) return;
            var cell = state.Cells[order.OccupiedAt];
            if (state.Index-order.OccupiedAt > order.Rows*2) order.OccupiedAt = -1;
            else if (CompanionNativeContact.Loaded(state.X+cell.X,state.Y+cell.Y) &&
                Collision.EmptyTile(state.X+cell.X,state.Y+cell.Y))
            {
                state.Index = order.OccupiedAt;
                order.OccupiedAt = -1;
                order.Excluded = order.Layer = 0;
                state.ShapePulses = 0;
            }
        }
    }
}
