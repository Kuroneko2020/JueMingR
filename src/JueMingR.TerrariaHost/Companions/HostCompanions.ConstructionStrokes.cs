using System;
using JueMingR.TerrariaHost.Blueprint;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private static bool ContinuousRemoval(TaskWorldHand hand) =>
            hand.Removal?.Region != null && hand.Source != null && !hand.Source.channel && hand.Source.shoot <= 0 &&
            (hand.Operation == "mine" || hand.Operation == "remove_wall");

        // Scan only this tool's reach. Start at the last proven point and
        // wrap once, so a newly open natural wall edge can run backwards.
        // An unfinished local search never consumes the outer span cursor.
        private bool LocalRemoval(Actor actor, BlueprintWork state, ushort layer, int slot, TaskWorldHand prior,
            out HostBlueprint.DemolitionTarget target,out bool pending)
        {
            target = null;
            pending = false;
            var order = state.Order;
            int cursor = prior == null ? order.LocalCursor : 0;
            if (prior == null) order.LocalCursor = 0;
            var region = order.Site.Red;
            var body = actor.Body;
            var item = body.inventory[slot];
            var range = ActorTileReach(body);
            range.GetTileRegion(body,out int left,out int top,out int right,out int bottom,item.tileBoost);
            left = Math.Max(left,region.Bounds.Left);
            right = Math.Min(right,region.Bounds.RightExclusive-1);
            top = Math.Max(top,region.Bounds.Top);
            bottom = Math.Min(bottom,region.Bounds.BottomExclusive-1);
            if (left > right || top > bottom) return false;
            bool Reverse(int row) => ((row-region.Bounds.Top)&1) != 0;
            int width = right-left+1, total = width*(bottom-top+1), start = 0;
            if (prior != null)
            {
                var p = prior.Point;
                if (p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom)
                {
                    // A flying approach may have admitted the second tile
                    // before the first. Re-open the leading edge as the
                    // moving hand gains reach instead of stranding that lip.
                    start=(p.Y-top)*width;
                    if (prior.Operation!="mine" || Math.Abs(body.velocity.X)<.01f)
                        start+=(Reverse(p.Y) ? right-p.X : p.X-left)+1;
                }
            }
            for (int i=cursor; i<total; i++)
            {
                if (!order.Inspect())
                {
                    // A live swing may end here. Only the planner can wait
                    // across ticks and must recheck its original target.
                    if (prior == null) { order.LocalCursor = i; pending = true; }
                    return false;
                }
                int index = (start+i)%total;
                int y = top+index/width;
                int x = Reverse(y) ? right-index%width : left+index%width;
                // Preserve the next walkable part of this run, including
                // its lip. Resume the outer cursor after the native swing.
                if (prior!=null && StopsAtNextSupport(body,order,x,y)) return false;
                if (!region.Contains(x,y) || !CompanionNativeContact.Loaded(x,y) ||
                    (HostBlueprint.DemolitionLayers(Main.tile[x,y]) & layer) == 0 ||
                    !body.IsInTileInteractionRange(x,y,range,item.tileBoost) ||
                    !state.Owner.TryCrewDemolition(region,x,y,(ushort)~layer,out var next,body) ||
                    !state.Owner.DemolitionTool(next,body,item)) continue;
                var candidate = RemovalWork(actor.TaskWork.Current,state,next,slot);
                if (!ConstructionPermitted(candidate) || ConstructionOccupied(actor,candidate,state.Owner)) continue;
                if (prior!=null && order.Excluded==0)
                {
                    next=WorkBeforeDrop(actor.TaskWork.Current,state,next,slot,out bool exhausted);
                    if (exhausted) return false;
                }
                target = next;
                return true;
            }
            return false;
        }

        // A gap breaks a walking run, not the current tool's reach. Offer
        // detached work on this level before losing the last support. Only
        // real tool-admitted alternatives can displace the original target.
        private HostBlueprint.DemolitionTarget WorkBeforeDrop(TaskExecution step,BlueprintWork state,
            HostBlueprint.DemolitionTarget target,int slot,out bool exhausted)
        {
            exhausted=false;
            var body=step.Actor.Body;
            int y=target.Y;
            if (target.Operation!="mine" || target.Bounds.Width!=1 || target.Bounds.Height!=1 ||
                body.mount.Active || body.gravDir!=1 ||
                !UnderFoot(target.Bounds,body,body.Bottom) && !ApproachingLanding(body,target.Bounds) ||
                RunSupport(target.X-1,y) || RunSupport(target.X+1,y)) return target;
            var range=ActorTileReach(body);
            var item=body.inventory[slot];
            range.GetTileRegion(body,out int left,out _,out int right,out _,item.tileBoost);
            left=Math.Max(left,target.Region.Bounds.Left);
            right=Math.Min(right,target.Region.Bounds.RightExclusive-1);
            // A descending edge can be the only work still reachable
            // from this last step. Include its two diagonal neighbours
            // before cutting away the foothold; never mine the landing.
            bool edge=UnderFoot(target.Bounds,body,body.Bottom) && !RunSupport(target.X,y+1);
            for (int row=y;row<=y+(edge ? 1 : 0);row++)
            for (int x=row==y ? left : target.X-1;x<=(row==y ? right : target.X+1);x++)
            {
                if (!state.Order.Inspect()) { exhausted=true; break; }
                if (x==target.X || !target.Region.Contains(x,row) || !CompanionNativeContact.Loaded(x,row) ||
                    !body.IsInTileInteractionRange(x,row,range,item.tileBoost) ||
                    !state.Owner.TryCrewDemolition(target.Region,x,row,(ushort)~target.Layer,out var next,body) ||
                    row!=y && next.Bounds.Left*16<body.position.X+body.width && next.Bounds.Right*16>body.position.X ||
                    UnderFoot(next.Bounds,body,body.Bottom) || ApproachingLanding(body,next.Bounds) ||
                    !state.Owner.DemolitionTool(next,body,item)) continue;
                var work=RemovalWork(step,state,next,slot);
                if (ConstructionPermitted(work) && !ConstructionOccupied(step.Actor,work,state.Owner)) return next;
            }
            return target;
        }

        // Called after this ItemCheck's pre-image was closed. Transfer only
        // the original selection and the same held tool. Proof, position,
        // retry accounting and authority checks belong to the new cell.
        private bool ContinueRemoval(Actor actor, TaskWorldHand hand, bool stripped)
        {
            if (!ContinuousRemoval(hand) || hand.Cancelled || hand.Previous < 0 ||
                hand.NativeAt != Main.GameUpdateCount || actor.DrainingActions || actor.Body.dead ||
                actor.TaskWork?.Current != hand.Execution || actor.TaskWork.Paused || actor.TaskTravel?.Temporary == true ||
                actor.Body.selectedItem != hand.Slot || !ActorTileReachReady(actor.Body) ||
                !(hand.Execution.State is BlueprintWork state) || state.Work?.Hand != hand || !state.Order.Site.Current ||
                !ReferenceEquals(hand.Source,actor.Body.inventory[hand.Slot]) || hand.Source.type != hand.Type ||
                hand.Source.stack != hand.Stack || !ReferenceEquals(state.Work.Inventory,actor.Body.inventory)) return false;
            HostBlueprint.DemolitionTarget next;
            if (stripped)
            {
                if (!state.Owner.TryCrewDemolition(hand.Removal.Region,hand.Point.X,hand.Point.Y,
                    unchecked((ushort)~HostBlueprint.TaskTileBody),out next,actor.Body)) return false;
            }
            else if (!LocalRemoval(actor,state,hand.Removal.Layer,hand.Slot,hand,out next,out _)) return false;
            var work = RemovalWork(hand.Execution,state,next,hand.Slot);
            if (!ConstructionPermitted(work) || ConstructionOccupied(actor,work,state.Owner) ||
                !ConstructionSourceCurrent(actor,work,hand.Type,state.Owner)) return false;

            if (Main.netMode == 1) state.HasUnconfirmedWork = true;
            else if (!stripped) state.Moves++;
            if (!stripped) state.Order.Changed = true;
            state.Work = work;
            work.Started = Main.GameUpdateCount;
            BindWorldHand(hand.Execution,work,work.Before,hand.Slot,hand.Source,-1,0);
            work.Hand.Previous = hand.Previous;
            work.Hand.InheritedSwing = true;
            BindBlueprintHand(hand.Execution,state);
            return true;
        }
    }
}
