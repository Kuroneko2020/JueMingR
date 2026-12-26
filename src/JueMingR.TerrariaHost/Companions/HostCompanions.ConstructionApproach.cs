using System;
using Microsoft.Xna.Framework;
using Terraria;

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
            for (int i=0;i<=2*area.HorizontalRadius;i++)
            {
                int x=area.X+((i&1)==0 ? i/2 : -(i+1)/2);
                if (!state.Order.Inspect()) break;
                if (!WorldGen.InWorld(x,y,5) || CompanionRouteGrid.Classify(x,y)!=CompanionRouteGrid.Solid ||
                    !Open(x,-1) && !Open(x,1) ||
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
                { Travel=actor.TaskTravel,Started=Main.GameUpdateCount,Hook=mobility.HookType };
            return true;
        }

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
                CompanionRouteGrid.Classify(edge.X,edge.Y)!=CompanionRouteGrid.Solid) return false;
            var red=order.Site.Red;
            int side=((edge.Y-red.Bounds.Top)&1)==0 ? 1 : -1;
            // The first cell can be the only tile under an overhanging
            // foot. Its neighbour proves there is a real, tool-admitted
            // stroke to make. Revisit the protected lip from the new stand.
            bool revisit=order.Column>0 && order.DeferredFooting is Point old &&
                old.Y==edge.Y && old.X==edge.X-side &&
                body.Hitbox.Left<(old.X+1)*16 && body.Hitbox.Right>old.X*16 &&
                CompanionRouteGrid.Classify(old.X,old.Y)==CompanionRouteGrid.Solid;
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
                if (!order.Inspect() || !red.Contains(x,edge.Y) ||
                    CompanionRouteGrid.Classify(x,edge.Y)!=CompanionRouteGrid.Solid) break;
                var tile=Main.tile[x,edge.Y];
                var feet=new Vector2(x*16+8,edge.Y*16);
                if (tile.slope()!=0 || tile.halfBrick() || Main.tileSand[tile.type] ||
                    CompanionZoneMotion.AtFeet(body,feet) ||
                    !CompanionMobilityGeometry.TransportSpace(CompanionNativeContact.TopLeft(body,feet),body.width,body.height)) break;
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
            bool landed=!trip.Travel.Temporary && CompanionNativeContact.ObservedSupport(body) &&
                (trip.Travel.Arrived || Vector2.DistanceSquared(body.Bottom,trip.Travel.Feet)<=12*12) &&
                Math.Abs(body.velocity.X)<=1;
            bool interrupted=order.Site.Completed || climbing && actor.Mobility.Observed.Ready &&
                trip.Hook!=actor.Mobility.Observed.HookType;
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
