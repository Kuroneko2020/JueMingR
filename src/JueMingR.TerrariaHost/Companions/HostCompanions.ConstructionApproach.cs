using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // A hand may neither interrupt a hook ascent nor cut the runway
        // ahead of the next stroke. Travel belongs to the existing navigator.
        // The edge survives arrival only to bound this run's inherited swing.
        private sealed class ConstructionApproachTrip
        {
            internal TaskTravel Travel;
            internal uint Started;
            internal Point? Edge;
            internal int Sign, Hook;
            internal ApproachProgress Progress;
            internal Vector2? Ground;
            private bool lifted;

            // A real up-and-back jump on the same patch of floor is a
            // failed ascent, even if the navigator has changed programs.
            // A higher landing or a crossing is still part of the route.
            internal bool Returned(Actor actor,bool supported)
            {
                var body=actor.Body;
                var mobility=actor.Mobility.Observed;
                if (Travel.Temporary || body.gravDir!=1 || body.mount.Active || mobility.Wet ||
                    mobility.Pulley || mobility.GrappleAttached || mobility.GrappleInFlight)
                { Ground=null; lifted=false; return false; }
                var feet=body.Bottom;
                if (!supported || body.velocity.Y!=0)
                {
                    if (body.velocity.Y<0 && Ground.HasValue && feet.Y<=Ground.Value.Y-8) lifted=true;
                    return false;
                }
                bool failed=lifted && Ground.HasValue && Math.Abs(feet.Y-Ground.Value.Y)<=1 &&
                    Math.Abs(feet.X-Ground.Value.X)<=body.width && Travel.Feet.Y<feet.Y-16;
                Ground=feet;
                lifted=false;
                return failed;
            }
        }

        // A long crossing can consume the entire local stall allowance
        // before the hook fires. Credit only new distance made good, under
        // the ordinary world-use deadline, including on the way back.
        private struct ApproachProgress
        {
            private float nearest;
            private uint? advanced;
            internal bool Expired(uint start,Vector2 feet,Vector2 goal,bool executing)
            {
                float distance=Vector2.Distance(feet,goal);
                if (!advanced.HasValue || distance<=nearest-16)
                {
                    nearest=distance;
                    advanced=Main.GameUpdateCount;
                }
                return !executing && Main.GameUpdateCount-advanced.Value>=600 || Main.GameUpdateCount-start>=3600;
            }
        }

        // A ledge that cannot be mined from below can itself be the way up.
        // The normal footing filter quite correctly rejects it as a mining
        // stance. Request arrival only, then replan the hand from real feet.
        private bool TryPerchWork(Actor actor,BlueprintWork state,WorldUse work,ArrivalSearch area)
        {
            var body=actor.Body;
            var mobility=actor.Mobility.Observed;
            int y=area.Y;
            float rise=body.Bottom.Y-y*16;
            if (state.Order.Site.Red==null || state.Order.Exit?.Landed==true || work.Operation!="mine" ||
                body.gravDir!=1 || body.mount.Active || !mobility.Ready || mobility.HookRange<=0 ||
                mobility.Wet || mobility.Pulley || mobility.GrappleAttached || mobility.GrappleInFlight ||
                rise<=CompanionRouteGrid.JumpRise(mobility) || rise>mobility.HookRange+body.height ||
                !CompanionNativeContact.ObservedSupport(body)) return false;
            bool Open(int x,int side) => CompanionRouteGrid.Classify(x+side,y)==CompanionRouteGrid.Air &&
                CompanionRouteGrid.Classify(x+2*side,y)==CompanionRouteGrid.Air;
            Vector2? perch=null;
            // Under a two-thick lip, the exposed hook point can be one
            // row below a genuine landing on the top. Keep those distinct.
            if (state.Order.Inspect() && CompanionRouteGrid.Classify(area.X,y-1)==CompanionRouteGrid.Solid &&
                CompanionRouteGrid.Classify(area.X,y+1)==CompanionRouteGrid.Air &&
                TryFooting(body,mobility,area,new Point(area.X,y-1),out var upper,out _) &&
                !CompanionZoneMotion.AtFeet(body,upper)) perch=upper;
            for (int i=0;i<=2*area.HorizontalRadius;i++)
            {
                int x=area.X+((i&1)==0 ? i/2 : -(i+1)/2);
                if (!state.Order.Inspect()) break;
                if (!WorldGen.InWorld(x,y,5)) continue;
                bool platform=x==work.Point.X && CompanionRouteGrid.Classify(x,y)==CompanionRouteGrid.Platform &&
                    Main.tile[x,y].type==TileID.Platforms;
                if (!platform && CompanionRouteGrid.Classify(x,y)!=CompanionRouteGrid.Solid ||
                    x!=work.Point.X && !Open(x,-1) && !Open(x,1) ||
                    !TryFooting(body,mobility,area,new Point(x,y),out var feet,out _) ||
                    CompanionZoneMotion.AtFeet(body,feet)) continue;
                // A permanent bank within reach is better than a step
                // we would have to break underneath ourselves.
                if (!state.Order.Site.Red.Contains(x,y) && ConstructionStance(actor,state,work,feet,true))
                { perch=feet; break; }
                if (!perch.HasValue) perch=feet;
            }
            if (!perch.HasValue) return false;
            SetTaskTravel(actor,new TaskTravel { Feet=perch.Value,Name="作业地点" });
            state.Order.Perch=new ConstructionApproachTrip
                { Travel=actor.TaskTravel,Started=Main.GameUpdateCount,Hook=mobility.HookType,Ground=body.Bottom };
            return true;
        }

        // The platform classification also includes the tops of tables.
        // Only a real flat platform can extend an ordinary walk-and-cut run.
        private static bool RunSupport(int x,int y)
        {
            var kind=CompanionRouteGrid.Classify(x,y);
            if (kind!=CompanionRouteGrid.Solid && kind!=CompanionRouteGrid.Platform) return false;
            var tile=Main.tile[x,y];
            return (kind==CompanionRouteGrid.Solid || tile.type==TileID.Platforms) &&
                !tile.halfBrick() && tile.slope()==0 && !Main.tileSand[tile.type];
        }

        // A shaped lip may be the first block we cut from the next stand.
        // It need not be a flat destination itself. Only keep it when the
        // adjacent tile offers a real place to step before giving up height.
        private static bool CanStepAlong(Player body,int x,int y)
        {
            if (!RunSupport(x,y)) return false;
            var feet=new Vector2(x*16+8,y*16);
            return !CompanionZoneMotion.AtFeet(body,feet) &&
                CompanionMobilityGeometry.TransportSpace(CompanionNativeContact.TopLeft(body,feet),body.width,body.height);
        }

        private static bool RunEdge(int x,int y) =>
            CompanionRouteGrid.Classify(x,y)==CompanionRouteGrid.Solid || RunSupport(x,y);

        private static bool StopsAtNextSupport(Player body,ConstructionOrder order,int x,int y) =>
            order.Perch?.Edge is Point edge && y==edge.Y && Math.Abs(body.Bottom.Y-y*16)<=1 &&
            (x-(int)(body.Bottom.X/16))*order.Perch.Sign>=0;

        // Start from the scan edge, even if we are already standing in
        // the middle of this span. Walk one hand range along intact floor
        // before cutting behind us. Never move off the end or assume a drop
        // is safe. The last support still goes through CanDropFromWork.
        private bool AdvanceAlongSupport(Actor actor,BlueprintWork state,Point edge)
        {
            var order=state.Order;
            var body=actor.Body;
            if (order.Exit?.Landed==true || order.Excluded!=0 ||
                body.gravDir!=1 || body.mount.Active || Math.Abs(body.Bottom.Y-edge.Y*16)>1 ||
                !CompanionNativeContact.ObservedSupport(body) ||
                !RunEdge(edge.X,edge.Y)) return false;
            var red=order.Site.Red;
            int side=((edge.Y-red.Bounds.Top)&1)==0 ? 1 : -1;
            // The first cell can be the only tile under an overhanging
            // foot. Its neighbour proves there is a real, tool-admitted
            // stroke to make. Revisit the protected lip from the new stand.
            bool revisit=order.Column>0 && order.DeferredFooting is Point old &&
                old.Y==edge.Y && old.X==edge.X-side &&
                body.Hitbox.Left<(old.X+1)*16 && body.Hitbox.Right>old.X*16 &&
                RunEdge(old.X,old.Y);
            if (revisit) edge.X-=side;
            if (order.Perch?.Edge==edge) return false;
            int here=(int)(body.Bottom.X/16);
            int ahead=(here-edge.X)*side;
            if (ahead < -1) return false;
            ActorTileReach(body).GetRanges(out int reach,out _);
            if (!order.HasRoom(Math.Max(reach,ahead))) return false;
            int steps=0,connected=0;
            for (int d=1;d<=Math.Max(reach,ahead);d++)
            {
                int x=edge.X+d*side;
                if (!order.Inspect() || !red.Contains(x,edge.Y) || !CanStepAlong(body,x,edge.Y)) break;
                if (d<=reach) steps=d;
                connected=d;
            }
            // A disconnected floor at the same height is not this run.
            if (ahead>connected) return false;
            var goal=new Vector2((edge.X+steps*side)*16+8,edge.Y*16);
            if (steps==0) { order.Perch=null; return false; }
            order.Perch=new ConstructionApproachTrip { Edge=edge,Sign=side,Started=Main.GameUpdateCount };
            if (Math.Abs(goal.X-body.Bottom.X)<12) return false;
            if (revisit) order.Column--;
            SetTaskTravel(actor,new TaskTravel { Feet=goal,Name="作业地点" });
            order.Perch.Travel=actor.TaskTravel;
            return true;
        }

        private bool WaitForPerch(TaskExecution step,BlueprintWork state)
        {
            var actor=step.Actor;
            var order=state.Order;
            var trip=order.Perch;
            if (trip?.Travel==null) return false;
            if (trip.Travel!=actor.TaskTravel) { order.Perch=null; return false; }
            var body=actor.Body;
            bool climbing=!trip.Edge.HasValue;
            // The navigator can offer a real, settled hook instead of
            // standing on top. Keep the same target, slot and time limit.
            if (climbing && state.Work?.Anchor != null && !trip.Travel.Temporary &&
                CanMineOwnAnchor(actor,state.Work))
            {
                order.Perch=null;
                SetTaskTravel(actor,null);
                return false;
            }
            // A turn-over still carries horizontal momentum on its first
            // floor frame. Keep the trip through braking: relinquishing it
            // here lets the scan reject the very support we just reached.
            bool supported=!trip.Travel.Temporary && CompanionNativeContact.ObservedSupport(body);
            bool landed=supported &&
                (trip.Travel.Arrived || Vector2.DistanceSquared(body.Bottom,trip.Travel.Feet)<=12*12) &&
                Math.Abs(body.velocity.X)<=(climbing ? .01f : 1f);
            bool interrupted=order.Site.Completed || climbing && actor.Mobility.Observed.Ready &&
                trip.Hook!=actor.Mobility.Observed.HookType;
            // A long approach can bring a lower face within native reach.
            // Before retrying a failed jump, offer it to the same tool. A
            // miss does not reset the trip or consume the outer scan cursor.
            if (climbing && !landed && !interrupted && trip.Returned(actor,supported) &&
                state.Work is WorldUse work && work.Hand==null && work.Anchor==null &&
                order.Excluded==0 && ActorTileReachReady(body) &&
                ReferenceEquals(work.Inventory,body.inventory) &&
                ReferenceEquals(work.Selected,body.inventory[work.Chosen]) && work.Selected.type==state.MaterialType)
            {
                bool found=LocalRemoval(actor,state,work.Removal.Layer,work.Chosen,null,out var next,out _);
                order.LocalCursor=0;
                if (found)
                {
                    state.Work=RemovalWork(step,state,next,work.Chosen);
                    order.Perch=null;
                    SetTaskTravel(actor,null);
                    return false;
                }
            }
            if (!landed && !interrupted &&
                !trip.Progress.Expired(trip.Started,body.Bottom,trip.Travel.Feet,trip.Travel.Temporary)) return true;
            if (landed && climbing && state.Work!=null)
            {
                // Several previously inaccessible cells may now be behind
                // the cursor, on the very lip we reached. Offer them again
                // before cutting into the run. Stay within this same span.
                int side=((state.Work.Point.Y-order.Site.Red.Bounds.Top)&1)==0 ? 1 : -1;
                int skipped=(state.Work.Point.X-(int)(trip.Travel.Feet.X/16))*side;
                if (skipped>0 && skipped<=order.Column)
                {
                    order.Column-=skipped;
                    order.Excluded=order.Layer=0;
                }
            }
            if (climbing) order.Perch=null;
            else trip.Travel=null;
            SetTaskTravel(actor,null);
            state.Work=null;
            if (!landed && !interrupted && climbing) SkipConstructionLayer(state,ConstructionGap.Route);
            return true;
        }
    }
}
