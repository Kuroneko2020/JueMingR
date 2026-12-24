using System;
using System.Collections.Generic;
using JueMingR.Platform.Companions;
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
            bool wall=work.Operation=="place_wall";
            if (!work.Placement.HasValue && !state.Owner.CompanionAttachment(p.X,p.Y,work.Selected,wall))
            {
                // A dry single tile or a wall failed its attachment check.
                // Liquids can independently veto a tile, so keep that case
                // with the other placement conditions.
                var raw=Main.tile[p.X,p.Y];
                return wall || raw.liquid==0 && !raw.checkingLiquid() ? ConstructionGap.Support : ConstructionGap.Shape;
            }
            if (work.Operation == "place_tile" && !work.Placement.HasValue &&
                !body.Hitbox.Intersects(WorkPixels(work)) && HostBlueprint.OrdinaryPlacementOccupied(p.X,p.Y,work.Selected,
                    conversion:Main.tileMoss[work.Selected.createTile]))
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
            // The sweep direction is only a preference. Check the lane on
            // the actual free side of the work, or straight up over the
            // projection when placing a floor below an open shaft.
            if (target.Left >= box.Right && OpenBuildLane(actor,box,-1,Math.Max(0,box.Right-left)) ||
                target.Right <= box.Left && OpenBuildLane(actor,box,1,Math.Max(0,right-box.Left))) return true;
            int rise=box.Bottom-state.Y*16;
            return target.Top>=box.Bottom && rise<=16*CompanionNavigator.ConstructionRise(actor.Body,actor.Mobility) &&
                CompanionMobilityGeometry.TransportSpace(new Vector2(box.X,box.Y-rise),box.Width,box.Height+rise);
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
            if (work.Removal != null && work.Operation=="mine") return !UnderFoot(work.Removal.Bounds,body,feet) || !candidate && work.Removal.Worker==body;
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

        private static bool ClearWorkLane(Vector2 from,Vector2 to,int width,int height) =>
            CompanionMobilityGeometry.TransportSpace(new Vector2(Math.Min(to.X,from.X)-width*.5f,from.Y-height),
                width+(int)Math.Ceiling(Math.Abs(to.X-from.X)),height) &&
            CompanionMobilityGeometry.TransportSpace(new Vector2(to.X-width*.5f,Math.Min(from.Y,to.Y)-height),
                width,height+(int)Math.Ceiling(Math.Abs(to.Y-from.Y)));

        // Direct air control travels horizontally before pressing Jump.
        // Empty space is not proof of a walkable run-up. Check native support
        // through the takeoff spot, leaving gaps and changes of elevation to
        // ordinary navigation. A rider already hovering needs no ground.
        private static bool SupportedRunUp(Player body,float x)
        {
            float delta=x-body.Bottom.X;
            int steps=Math.Max(1,(int)Math.Ceiling(Math.Abs(delta)/8));
            for (int i=0;i<=steps;i++)
                if (!CompanionNativeContact.Supported(body,body.position+new Vector2(delta*i/steps,0))) return false;
            return true;
        }

        // Probe just the current column and the two adjacent work lanes.
        // The approach remains owned by this single work item. Ordinary
        // terrain search is still responsible for detours and long trips.
        private bool TryAirWork(Actor actor,BlueprintWork state,WorldUse work,ArrivalSearch area)
        {
            var body=actor.Body;
            var mobility=actor.Mobility.Observed;
            int rise=CompanionNavigator.ConstructionRise(body,actor.Mobility);
            if (body.gravDir!=1 || !mobility.Ready || mobility.Controlled || mobility.Wet || mobility.Pulley ||
                mobility.GrappleAttached || mobility.GrappleInFlight || actor.Mobility.AwaitingEquipmentObservation ||
                body.mount.Active && !mobility.UnlimitedMountHover) return false;
            var feet=body.Bottom;
            // On foot the next jump starts from a real contact. If the
            // preceding press happened in midair, let ordinary navigation
            // finish the jump onto an available platform first.
            if (!body.mount.Active && !mobility.WingAbilities && !CompanionNativeContact.ObservedSupport(body)) return false;
            // A last solid can be exactly where the worker is standing.
            // In an open shaft a horizontal search can never free that
            // space. Aim just above it, in reach of a downward use.
            bool clearBody=work.Operation=="place_tile" && Main.tileSolid[work.Selected.createTile] &&
                !Main.tileSolidTop[work.Selected.createTile] &&
                body.Hitbox.Intersects(WorkPixels(work));
            float targetY=(area.Y+Math.Max(1,area.VerticalRadius-2))*16;
            bool descend=area.Y*16>=feet.Y;
            if (clearBody) targetY=WorkPixels(work).Top-4;
            else if (descend) targetY=(area.Y+1)*16;
            else targetY=Math.Min(feet.Y,targetY);
            float dy=feet.Y-targetY;
            if (dy==0 && !mobility.UnlimitedMountHover || Math.Abs(dy)>32*16 ||
                Math.Abs(area.X-feet.X/16)>(mobility.UnlimitedMountHover ? 96 : 24)) return false;
            int width=body.width,height=body.height;
            if (descend || dy>CompanionRouteGrid.JumpRise(mobility))
            {
                var mount=CompanionNavigator.WorkMount(body,mobility);
                if (mount.Valid) { width=mount.Width; height=mount.Height; }
                else if (descend && !mobility.UnlimitedMountHover || dy>rise*16) return false;
            }
            int radius=Math.Max(1,area.HorizontalRadius-1);
            int side=state.Order.Side!=0 ? state.Order.Side : feet.X<(area.X+.5f)*16 ? -1 : 1;
            for (int i=0;i<9;i++)
            {
                int offset=i<3 ? Math.Min(3,radius) : i<5 ? radius : i<7 ? Math.Max(1,radius-1) : area.HorizontalRadius;
                float x=i==0 ? feet.X : (area.X+.5f+offset*side*(i%2==1?1:-1))*16;
                float y=(clearBody && i>0 || area.Takeoff.HasValue && !descend &&
                    feet.Y<=(area.Y+area.VerticalRadius-1)*16) ? feet.Y :
                    i>=7 ? (area.Y+area.VerticalRadius-1)*16 : targetY;
                var point=new Vector2(x,y);
                if (Vector2.DistanceSquared(feet,point)<4 || !ConstructionStance(actor,state,work,point,true) ||
                    !ClearWorkLane(feet,point,width,height) ||
                    !body.mount.Active && x!=feet.X && !SupportedRunUp(body,x)) continue;
                SetTaskTravel(actor,new TaskTravel { Feet=point,Name="作业地点",AirWork=true });
                return true;
            }
            // A roof can lie between the chosen takeoff and a lower hand.
            // From the roof allow one turn down outside the eaves, even
            // after a trip to the roof. That lower waypoint cannot itself
            // qualify as a roof stop. Both legs still require clearance.
            bool fromRoof=descend && area.Y>=state.Y && area.Takeoff?.Y<=state.Y*16 && feet.Y<=state.Y*16;
            if (mobility.UnlimitedMountHover && (!area.Takeoff.HasValue || fromRoof) && state.View!=null)
            {
                bool over=feet.Y>state.Y*16 && Math.Abs(area.X-feet.X/16)>12;
                if (!over && !descend) return false;
                int bank=feet.X/16<state.X+state.View.Width*.5f ? -1 : 1;
                for (int k=0;k<2;k++,bank=-bank)
                {
                    int edge=bank<0 ? state.X-2 : state.X+state.View.Width+2;
                    float level=over ? state.Y*16-8 : Math.Min(area.Y+area.VerticalRadius-1,state.Y+state.View.Height)*16;
                    var outside=new Vector2(edge*16,level);
                    var across=new Vector2((area.X+.5f+(over?0:bank*radius))*16,level);
                    if (Math.Abs(outside.X-feet.X)>24*16 || Math.Abs(outside.Y-feet.Y)>32*16 ||
                        !ClearWorkLane(feet,outside,width,height) || !ClearWorkLane(outside,across,width,height) ||
                        !over && !ConstructionStance(actor,state,work,across,true)) continue;
                    area.Takeoff=outside;
                    SetTaskTravel(actor,new TaskTravel { Feet=outside,Name="作业地点",AirWork=true });
                    return true;
                }
            }
            return false;
        }

        // A distant cell's nearest solid floor may be outside tile reach.
        // Approach that takeoff with normal navigation, then choose an air
        // lane from the observed body. There is only one such detour per trip.
        private bool ApproachTakeoff(Actor actor,BlueprintWork state,ArrivalSearch area)
        {
            var body=actor.Body;
            int side=area.X<state.X+state.View.Width/2 ? -1 : 1;
            if (Math.Abs(area.X-body.Bottom.X/16)<=area.HorizontalRadius+2 || body.gravDir!=1) return false;
            for (int n=0;n<4;n++)
            {
                int x=area.X+(n%2==0 ? 0 : side*3);
                int y=n<2 ? state.Y : state.Y+state.View.Height;
                if (WorldGen.InWorld(x,y,5) && TryFooting(body,actor.Mobility.Observed,area,new Point(x,y),out var feet,out _) &&
                    !CompanionZoneMotion.AtFeet(body,feet))
                {
                    SetTaskTravel(actor,new TaskTravel { Feet=feet,Name="作业地点" });
                    return true;
                }
            }
            return false;
        }

        private CompanionTaskOutcome ApproachConstructionWork(Actor actor,BlueprintWork state,WorldUse work)
        {
            if (state.Order.TripFailed(work.Point))
                return TaskOutcome("failed","前往此区域的路线受阻。",reason:"route-stalled");
            var area=work.Arrival ?? (work.Arrival=ConstructionApproach(actor,state,work));
            if (actor.TaskTravel is TaskTravel trip && !trip.Temporary)
            {
                float distance=Vector2.DistanceSquared(actor.Body.Bottom,trip.Feet);
                // Close to a ground destination the transport controller can
                // hold Down under a lip forever, even when its own progress
                // counter is being reset by repeated landing attempts.
                // Use the order's actual approach progress, not that counter.
                bool hover=actor.Body.mount.Active && actor.Mobility.Observed.UnlimitedMountHover;
                if ((trip.AirWork || hover) && actor.Body.velocity.LengthSquared()<.01f &&
                    Main.GameUpdateCount-(work.AdvancedAt ?? work.Started ?? Main.GameUpdateCount)>=48)
                    return TaskOutcome("failed","已知通路无法抵达原版作业范围。",reason:"stance");
                if (area.Takeoff==trip.Feet && (trip.Arrived || distance<=(trip.AirWork?6*6:16*16)))
                {
                    SetTaskTravel(actor,null);
                    area.AirChecked=false;
                }
                else if (trip.AirWork && distance<4) SetTaskTravel(actor,null);
            }
            RotateTaskFooting(actor,area,actor.TaskTravel?.Arrived==true && ActorTileReachReady(actor.Body));
            if (actor.TaskTravel==null && !area.AirChecked)
            {
                area.AirChecked=true;
                TryAirWork(actor,state,work,area);
            }
            if (actor.TaskTravel==null)
            {
                if (!FindTaskFooting(actor,area,out var feet,out bool exhausted,
                    landing=>ConstructionStance(actor,state,work,landing,true)))
                {
                    if (exhausted && !area.Takeoff.HasValue && state.View!=null && ApproachTakeoff(actor,state,area))
                    {
                        area.Takeoff=actor.TaskTravel.Feet;
                        return TaskTravelProgress(actor,"正在接近原版作业范围。");
                    }
                    return exhausted ? TaskOutcome("failed","已知通路无法抵达原版作业范围。",reason:"stance") :
                        TaskFootingWait(area);
                }
                var body=actor.Body;
                var delta=feet-body.Bottom;
                // Use the same direct hover control for nearby ordinary
                // feet. A target on a floor does not mandate dismounting
                // before the hand can use it.
                bool hover=body.mount.Active && actor.Mobility.Observed.UnlimitedMountHover &&
                    delta.LengthSquared()<96*96 && ClearWorkLane(body.Bottom,feet,body.width,body.height);
                SetTaskTravel(actor,new TaskTravel { Feet=feet,Name="作业地点",AirWork=hover });
            }
            return TaskTravelProgress(actor,"正在接近原版作业范围。");
        }
    }
}
