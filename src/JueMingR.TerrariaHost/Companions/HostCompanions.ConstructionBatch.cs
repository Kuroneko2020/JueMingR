using System;
using Microsoft.Xna.Framework;
using Terraria;
using JueMingR.TerrariaHost.Blueprint;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private const int StationSampleRadius=8;
        private const int StationSampleLimit=4*StationSampleRadius;

        // A local hand hold lasts only until the next native result. Renew
        // its walking intent with the actual stack, target and lead on each
        // handover. A forecast never grants permission to place or spend.
        private static void PlanWalkingHand(Actor actor,BlueprintWork state,WorldUse work)
        {
            var body=actor.Body;
            var item=work.Selected;
            var p=work.Point;
            float lead=p.X*16+8-body.Bottom.X;
            int dir=Math.Sign(lead);
            if (dir==0 || item==null || !item.autoReuse || item.createTile<0 ||
                !Main.tileSolid[item.createTile] || Main.tileSolidTop[item.createTile] ||
                body.mount.Active || body.gravDir!=1 || Math.Abs(body.Bottom.Y-p.Y*16)>=1 ||
                state.Order.Frontier.InFill(state,p) || !CompanionNativeContact.Loaded(p.X-dir,p.Y) ||
                !Main.tile[p.X-dir,p.Y].nactive() || !CompanionNativeContact.Loaded(p.X+dir,p.Y) ||
                CompanionZones.Current.Has(p.X+dir,p.Y,ZoneKind.Build) ||
                !state.Order.Frontier.PendingLike(state,work,p.X+dir,p.Y) ||
                !CompanionNativeContact.ObservedSupport(body)) return;

            // Match one tile per ItemCheck interval. A small correction
            // absorbs acceleration and neutral-input braking without chasing
            // the last pixels of interaction range.
            float adjustment=MathHelper.Clamp(Math.Abs(lead)-3*16,-3,4);
            work.Hand.PlacementPace=dir*(16+adjustment)/Math.Max(1,(int)(item.useTime*body.tileSpeed));
            actor.TaskTravel.WalkingHand=work.Hand;
        }

        internal static int WalkingHandInput(Player body,CompanionMobilityState mobility,TaskWorldHand hand)
        {
            var actor=hand.Execution.Actor;
            var observed=mobility.Observed;
            int dir=Math.Sign(hand.PlacementPace);
            if (hand.Cancelled || actor.TaskWorldHand!=hand || actor.TaskWork?.Current!=hand.Execution ||
                actor.TaskWork.Paused || hand.Source.IsAir || !observed.Ready || mobility.AwaitingEquipmentObservation ||
                observed.Controlled || observed.Wet || observed.Pulley || observed.DashActive || body.mount.Active ||
                body.gravDir!=1 || body.velocity.Y!=0 || dir*body.velocity.X>=Math.Abs(hand.PlacementPace) ||
                dir*(hand.Point.X*16+8-body.Bottom.X)<body.width*.5f) return 0;

            // Brake on known terrain, including the animation tail. In a
            // guest session never require a just-predicted block to stop.
            float speed=Math.Max(0,dir*body.velocity.X)+body.runAcceleration;
            float stop=speed+CompanionStepSelector.RestDrift(speed,body.runSlowdown);
            if (stop>16) return 0;
            var at=body.position+new Vector2(dir*Math.Max(body.width*.5f,stop),0);
            if (Main.netMode==1 && dir*(hand.Point.X*16+8-at.X-body.width*.5f)<8) return 0;
            return !CompanionZoneMotion.Enters(body,body.position,at) && CompanionNativeContact.Supported(body,at) ? dir : 0;
        }

        // Compare a few working positions once, on a new approach. Count
        // neighbouring tasks on the same row and column, not empty space
        // in the selection. Each real action still goes through the normal
        // tool, reach, occupancy, construction and receipt checks.
        private bool TryBatchStand(Actor actor,BlueprintWork state,WorldUse work,ArrivalSearch area)
        {
            var body=actor.Body;
            var native=actor.Mobility;
            var mobility=native.Observed;
            bool hover=body.mount.Active && mobility.UnlimitedMountHover;
            var order=state.Order;
            bool red=order.Site.Red!=null;
            if (body.gravDir!=1 || !mobility.Ready || native.AwaitingEquipmentObservation ||
                mobility.Controlled || mobility.Wet || mobility.Pulley || mobility.GrappleAttached ||
                mobility.GrappleInFlight || !hover && (body.mount.Active || !CompanionNativeContact.ObservedSupport(body)) ||
                area.Takeoff.HasValue || work.Selected==null ||
                // A solid multi-row fill already has a retreat order. A
                // spot inside that volume is not a reusable workstation.
                (red ? work.Removal==null : order.Frontier==null || order.Frontier.InFill(state,work.Point) ||
                    work.Operation!="place_tile" && work.Operation!="place_wall")) return false;

            var feet=body.Bottom;
            int floor=(int)Math.Round(feet.Y/16);
            int x0=area.X, y0=area.Y;
            ActorTileReach(body).GetRanges(out int rx,out int ry);
            int boost=ConstructionReach(body,work.Selected,work.Operation);
            rx+=boost;
            ry+=boost;
            if (Math.Abs(feet.X/16-x0)>96 || Math.Abs(floor-y0)>(hover ? 32 : ry+3)) return false;

            var points=order.Neighbours ?? (order.Neighbours=new Point[StationSampleLimit]);
            int count=0;
            void Sample(int x,int y)
            {
                if (!WorldGen.InWorld(x,y,5) || red && (!order.Site.Red.Contains(x,y) || !order.Inspect()) ||
                    !CompanionNativeContact.Loaded(x,y) || CompanionZones.Current.Has(x,y,ZoneKind.Build)) return;
                if (red ? (HostBlueprint.DemolitionLayers(Main.tile[x,y]) & work.Removal.Layer)!=0 :
                    order.Frontier.PendingLike(state,work,x,y))
                    points[count++]=new Point(x,y);
            }
            for (int d=1;d<=StationSampleRadius;d++)
            {
                Sample(x0-d,y0);
                Sample(x0+d,y0);
                Sample(x0,y0-d);
                Sample(x0,y0+d);
            }
            if (count==0) return false;

            // Keep a tile for braking. Compare the current lane, target
            // lane, both edges of hand range and an intermediate offset.
            // Each extra task can justify at most 32 tiles of extra travel.
            int reach=Math.Max(1,rx-1), best=0;
            Vector2 stand=default;
            int at=(int)(feet.X/16);
            for (int i=0;i<6;i++)
            {
                int x=i==0 ? x0 : i==1 ? at : x0+(i%2==0 ? 1 : -1)*(i<4 ? reach : Math.Min(3,reach));
                for (int j=0;j<(hover ? 5 : 3);j++)
                {
                    int y=j==0 ? floor : j==1 ? y0 : j==2 ? y0+1 :
                        j==3 ? y0+ry+1 : y0-Math.Max(1,ry-1);
                    if (j>0 && y==floor || !hover && Math.Abs(floor-y)>1) continue;
                    var point=new Vector2(x*16+8,y*16);
                    if (Math.Abs(x-x0)>reach || y0<y-ry-body.height/16 || y0>y+ry-1) continue;
                    int covered=0;
                    for (int k=0;k<count;k++)
                    {
                        var p=points[k];
                        if (Math.Abs(x-p.X)<=reach && p.Y>=y-ry-body.height/16 && p.Y<=y+ry-1) covered++;
                    }
                    if (covered==0) continue;
                    int score=covered*32-Math.Abs(x-at)-Math.Abs(y-floor);
                    if (score<=best) continue;
                    if (hover)
                    {
                        if (!ClearWorkLane(feet,point,body.width,body.height)) continue;
                    }
                    else if (!ProbeFooting(body,mobility,area,new Point(x,y),0,out point,out _)) continue;
                    if (!ConstructionStance(actor,state,work,point,true)) continue;
                    best=score;
                    stand=point;
                }
            }
            if (best==0) return false;
            if (!hover) area.Offered.Add(stand);
            SetTaskTravel(actor,new TaskTravel { Feet=stand,Name="作业地点",AirWork=hover,BatchStand=true });
            return true;
        }

        // Do not throw away the rest of this trip at first contact with
        // hand range. If we can already work but the approach stops making
        // progress, use the available opportunity instead of stalling.
        private static bool ApproachingBatch(Actor actor,WorldUse work,TaskTravel trip)
        {
            if (!trip.BatchStand || trip.Arrived || trip.LocalHold ||
                trip.AirWork && !(actor.Body.mount.Active && actor.Mobility.Observed.UnlimitedMountHover)) return false;
            return Vector2.DistanceSquared(actor.Body.Bottom,trip.Feet)>12*12 &&
                Main.GameUpdateCount-(work.AdvancedAt ?? work.Started.Value)<45;
        }
    }
}
