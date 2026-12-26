using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // Lifetime is one WorldUse's stand search. Changing the requested
        // stand or replacing an asynchronous route never clears visited feet.
        internal sealed class ConstructionTravel
        {
            private readonly HashSet<Point> visited = new HashSet<Point>();
            private Vector2 last;
            internal bool Rotated;

            internal ConstructionTravel(Vector2 feet)
            {
                last = feet;
                visited.Add(feet.ToTileCoordinates());
            }

            internal bool Advance(Vector2 feet)
            {
                if (Vector2.DistanceSquared(last,feet) < 16 * 16 || !visited.Add(feet.ToTileCoordinates()))
                    return false;
                last = feet;
                return true;
            }
        }

        private void ObserveConstructionTravel(Actor actor, BlueprintWork state, WorldUse work)
        {
            var travel = actor.TaskTravel;
            if (travel == null || travel.Temporary) return;
            var area = work.Arrival;
            var body = actor.Body;
            // Air manoeuvres and direct approaches still earn progress by
            // closing the original gap. Walking around a roof may have to
            // increase that distance until the worker clears the entrance.
            var distance = area?.Descent != null
                ? Vector2.Distance(body.Bottom,travel.Feet)
                : Vector2.Distance(body.Center,new Vector2(work.Point.X*16+8,work.Point.Y*16+8));
            bool closer = distance <= work.Closest - 16;
            if (closer) work.Closest = distance;
            bool advanced = false;
            if (area != null && actor.Behavior.Navigator.ReadConstructionStep(travel.Feet,out var feet))
            {
                if (area.Construction == null) area.Construction = new ConstructionTravel(feet);
                else advanced = area.Construction.Advance(feet);
            }
            if (closer || advanced) work.AdvancedAt = Main.GameUpdateCount;
            if (state.Order.Frontier==null || area==null || travel.AirWork || travel.Arrived ||
                area.Descent.HasValue || area.Takeoff.HasValue || area.Construction?.Rotated==true ||
                !actor.Behavior.Navigator.FixedStandSearchLimited(travel.Feet) ||
                actor.Behavior.Navigator.ReadTaskProgress(travel.Feet).Waiting!=CompanionNavigationWait.None) return;
            // A capped search from rest under the same goal can strand the
            // worker directly above a sloped stand. Survey the opposite face
            // while the original deadline still has time for real movement.
            int side=travel.Feet.X<(area.X+.5f)*16 ? 1 : -1;
            if (area.Construction==null) area.Construction=new ConstructionTravel(body.Bottom);
            area.Construction.Rotated=true;
            int reach=Math.Max(1,area.VerticalRadius-(body.height+15)/16);
            area.PreferredFooting=new Point(area.X+side*Math.Max(1,area.HorizontalRadius-2),
                area.Y+Math.Sign(body.Bottom.Y-area.Y*16)*(reach-1));
            area.PreferredChecked=false;
            area.UnprovenRoute=true;
            SetTaskTravel(actor,null);
        }

        // When the hand is just above a lower target, try the worker's
        // current platform lane before walking onto a short stair backed
        // by a solid post. This is a preferred ordinary stand, not a Down
        // command. The navigator still owns the drop and its actual landing.
        private void PreferPlatformDescent(Actor actor,BlueprintWork state,WorldUse work,ArrivalSearch area)
        {
            var body=actor.Body;
            var from=body.Bottom;
            int center=(int)(from.X/16), floor=(int)Math.Round(from.Y/16);
            if (body.gravDir!=1 || body.mount.Active || Math.Abs(body.velocity.Y)>.01f ||
                Math.Abs(center-area.X)>=area.HorizontalRadius || area.Y-floor>area.VerticalRadius ||
                !CompanionNativeContact.ObservedSupport(body) || !CompanionTerrain.TryDropThrough(body,out _)) return;
            int last=Math.Min(area.Y+area.VerticalRadius,floor+12);
            for (int y=floor+1;y<=last;y++)
            {
                if (!WorldGen.InWorld(center,y,5) || !CompanionNativeContact.Loaded(center,y)) return;
                var candidate=new Point(center,y);
                if (!ProbeFooting(body,actor.Mobility.Observed,area,candidate,0,out var feet,out var missing))
                {
                    if (missing.HasValue) return;
                    continue;
                }
                if (feet.Y>from.Y && ClearWorkLane(from,feet,body.width,body.height) &&
                    ConstructionStance(actor,state,work,feet,true))
                    area.PreferredFooting=candidate;
                return;
            }
        }

        // The underside of an overhang can be just beyond standing reach
        // even on its nearest floor. Offer a real launch only after the
        // ordinary stand survey ran out. The projected high hand must still
        // leave the worker an exit; landing and use recheck native state.
        private bool TrySuspendedTakeoff(Actor actor, BlueprintWork state, WorldUse work, ArrivalSearch area)
        {
            var body=actor.Body;
            if (state.Order.Frontier==null || state.Order.Frontier.Below(work.Point) ||
                work.Operation!="place_tile" || body.gravDir!=1) return false;
            int floor=state.Y+state.View.Height;
            int level=area.Y+Math.Max(1,area.VerticalRadius-2);
            if (level>=floor || !CompanionNavigator.WorkLift(body,actor.Mobility,(floor-level)*16)) return false;
            int side=area.X<state.X+state.View.Width/2 ? -1 : 1;
            for (int k=0;k<6;k++)
            {
                int offset=k<2 ? 3 : k<4 ? area.HorizontalRadius-1 : 2;
                int x=area.X+side*(k%2==0 ? offset : -offset);
                if (!WorldGen.InWorld(x,floor,5) ||
                    !ProbeFooting(body,actor.Mobility.Observed,area,new Point(x,floor),0,out var launch,out _) ||
                    CompanionZoneMotion.AtFeet(body,launch)) continue;
                var high=new Vector2(launch.X,level*16);
                if (!ClearWorkLane(launch,high,body.width,body.height) ||
                    !ConstructionStance(actor,state,work,high,true)) continue;
                SetTaskTravel(actor,new TaskTravel { Feet=launch,Name="作业地点" });
                return true;
            }
            return false;
        }

        // World-use expiry and terrain deadlines remain in force. A
        // suspended controller or pending search cannot reject a stance.
        private static bool ConstructionTravelPending(string reason) =>
            reason == "temporary_control" || reason == "waiting_for_world" || reason == "search_budget";
    }
}
