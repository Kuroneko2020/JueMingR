using System;
using System.Collections.Generic;
using JueMingR.Features.Blueprint;
using JueMingR.Platform.Companions;
using JueMingR.TerrariaHost.Blueprint;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        [Flags]
        internal enum ConstructionGap { None=0, Supplies=1, Tool=2, Reach=4, Shape=8, Zone=16, Unknown=32, Busy=64,
            Occupied=128, Stance=256, Refused=512, Route=1024, Unresolved=2048, Paint=4096, MossStone=8192, Support=16384,
            OwnerFeet=1<<15, OtherFeet=1<<16, OwnerHook=1<<17, OtherHook=1<<18, Reserved=1<<19,
            OwnLanding=1<<20, OwnHook=1<<21 }

        private const ConstructionGap SharedSupport = ConstructionGap.OwnerFeet | ConstructionGap.OtherFeet |
            ConstructionGap.OwnerHook | ConstructionGap.OtherHook | ConstructionGap.Reserved;

        private sealed class ConstructionOrder
        {
            internal HostBlueprint.CompanionSite Site;
            internal bool Recalling, Changed;
            internal readonly FishingThreats Threats = new FishingThreats();
            internal uint? LastThreat;
            internal NPC Attacker;
            internal int AttackerGeneration;
            internal ConstructionExit Exit;
            internal ConstructionApproachTrip Perch;
            internal uint? LandingSince;
            internal bool TriedSide, WarnedAboutSupport;
            internal Point? DeferredFooting, FinishingFooting;
            internal uint? MovingAside;
            internal int Side;
            internal BuildFrontier Frontier;
            // Remember one failed approach, not a forbidden rectangle.
            // A different height, working pose, capability or real change
            // remains eligible, including within the previous hand range.
            private (string Operation,Vector2 From,Vector2 To,int Span,int Left,int Right,
                (int Mode,CompanionMountChoice[] Mounts) Mobility)? stalled;
            internal void Stall(Actor actor,WorldUse work)
            {
                if (work.Arrival==null || actor.TaskTravel?.Temporary!=false) return;
                int column=(int)(actor.TaskTravel.Feet.X/16);
                stalled=(work.Operation,actor.Body.Bottom,actor.TaskTravel.Feet,Span,column,column,actor.Behavior.Navigator.ConstructionMode);
            }
            internal bool RepeatsApproach(Actor actor,WorldUse work,Vector2 feet)
            {
                if (!stalled.HasValue) return false;
                var route=stalled.Value;
                var body=actor.Body;
                if (route.Operation!=work.Operation || route.To.Y!=feet.Y || route.Span!=Span ||
                    !route.Mobility.Equals(actor.Behavior.Navigator.ConstructionMode) ||
                    Math.Abs(body.Bottom.X-route.From.X)>body.width ||
                    Math.Abs(body.Bottom.Y-route.From.Y)>body.height) return false;
                if (feet==route.To) return true;
                // Only the flat interior of a solid roof shares a blocked
                // ascent. Either lip can offer a distinct hook and a shaped
                // tile may be mined while hanging from its underside.
                if (Site.Red==null || work.Operation!="mine" || route.To.Y!=work.Point.Y*16 ||
                    body.Bottom.Y-feet.Y<=CompanionRouteGrid.JumpRise(actor.Mobility.Observed)+body.height) return false;
                int x=(int)(feet.X/16);
                int start=Math.Max(route.Left,Math.Min(route.Right,x));
                if (Math.Abs(x-start)>StationSampleRadius) return false;
                for (int i=Math.Min(start,x);i<=Math.Max(start,x);i++)
                    if (!Site.Red.Contains(i,work.Point.Y) || !CompanionNativeContact.Loaded(i,work.Point.Y) ||
                        CompanionRouteGrid.Classify(i,work.Point.Y)!=CompanionRouteGrid.Solid ||
                        !RunSupport(i,work.Point.Y) || !RunSupport(i-1,work.Point.Y) ||
                        !RunSupport(i+1,work.Point.Y)) return false;
                route.Left=Math.Min(route.Left,x);
                route.Right=Math.Max(route.Right,x);
                stalled=route;
                return true;
            }
            internal void ResumeTravel() => stalled=null;

            // The proposed work columns share one descent through the
            // same ceiling. Don't request that transfer again from the
            // same bank after testing a newly available opening.
            internal bool DescentFailed(Actor actor,WorldUse work,Point landing)
            {
                if (!stalled.HasValue || !Frontier.OnLowerFace(landing.Y)) return false;
                var trip=stalled.Value;
                var feet=actor.Body.Bottom;
                return trip.Operation==work.Operation && trip.To.Y==landing.Y*16 &&
                    trip.Mobility.Equals(actor.Behavior.Navigator.ConstructionMode) &&
                    Math.Abs(trip.From.X-feet.X)<=actor.Body.width && Math.Abs(trip.From.Y-feet.Y)<=actor.Body.height &&
                    feet.Y+actor.Body.height<trip.To.Y &&
                    Math.Abs((int)(trip.To.X/16)-landing.X)<=work.Arrival.HorizontalRadius;
            }
            internal Point? Bank;
            internal Point? ConflictingSupport;
            // Only native refusals allocate entries. No history survives
            // the order or controls an unrelated worker's next dispatch.
            internal Dictionary<(Point,string),(int Type,Point Feet,bool Exhausted)> Refused;
            internal ConstructionGap Gaps;
            internal int Span, Column;
            // A local search borrows this same tick's red-cell allowance.
            // Resume only while the outer cell is still waiting for a tool.
            internal int LocalCursor;
            internal Point[] Neighbours;
            internal bool HasRoom(int count) => scanFrame != Main.GameUpdateCount || scanned + count <= 96;
            private uint scanFrame;
            private int scanned;
            // Native hand completion and the outer planner may run in
            // either order. Share one existing red-cell allowance.
            internal bool Inspect()
            {
                if (scanFrame != Main.GameUpdateCount) { scanFrame = Main.GameUpdateCount; scanned = 0; }
                if (scanned >= 96) return false;
                scanned++;
#if DEBUG
                Inspected++;
#endif
                return true;
            }
            internal ushort Excluded, Layer;
            internal uint? Waiting, Verifying;
            internal int TimedOutSection = -1;
            internal long LastProgress = -1;
#if DEBUG
            internal long Inspected;
#endif

            internal void Next(BlueprintWork state)
            {
                LocalCursor = 0;
                Excluded = Layer = 0;
                Waiting = null;
                state.Awaiting = null;
                state.ShapePulses = 0;
                if (Site.Red == null) { state.Index = -1; return; }
                var span = Site.Red.Spans[Span];
                if (++Column >= span.RightExclusive - span.Left) { Span++; Column = 0; }
            }
        }

        private void PumpConstruction(TaskExecution step, BlueprintWork state)
        {
            var actor = step.Actor;
            var order = state.Order;
            var site = order.Site;
            void End(string message) => EndTask(actor,step.Job,"cancelled",message);
            if (CompanionZones.Current.ForbidBuild || !CompanionZones.Current.Ready)
            { End("当前世界已禁止AI拆建，施工停止。"); return; }
            if (Main.netMode == 1 && actor.Connection?.Finished != false)
            { End("连接已中断，施工停止。"); return; }
            if (!ReferenceEquals(site.Source,TaskBlueprint()) || !site.Current && !site.Completed)
            { End("施工范围已变化，已停止原来的工作。"); return; }
            if (order.Recalling) return;
            if (HoldConstructionForDefense(step,state)) return;
            if (site.Red != null)
            {
                if (order.Exit?.Returning == true) { PumpConstructionExit(step,state); return; }
                ObserveConstructionExit(actor,order);
                if (WaitForPerch(step,state)) return;
            }
            if (order.MovingAside.HasValue && !site.Completed)
            {
                var travel = actor.TaskTravel;
                if (WaitingToLeaveFooting(actor,travel,order.MovingAside.Value)) return;
                // Re-anchor only the same selected workstation after the
                // actual step. Otherwise the old pixel on the outside slope
                // looks like an intact exit and draws us back up the shaft.
                var body=actor.Body;
                if (travel!=null && travel.FootingShift!=0 && !travel.Temporary && body.velocity==Vector2.Zero &&
                    order.Exit is ConstructionExit exit && !exit.Offered && !exit.Landed &&
                    exit.Landing.Y==body.Bottom.Y && exit.Landing.ToTileCoordinates()==body.Bottom.ToTileCoordinates() &&
                    order.Site.Red.Contains((int)(body.Bottom.X/16),(int)(body.Bottom.Y/16)) &&
                    CompanionNativeContact.ObservedSupport(body))
                    exit.Landing=body.Bottom;
                order.MovingAside = null;
                SetTaskTravel(actor,null);
            }
            if (state.PendingHandReleased || state.Result != null)
            {
                bool changed = state.Result?.State == "succeeded";
                if (changed) state.Moves++;
                if (state.PendingHandReleased && state.Work.Hand.PickSubstrate.HasValue)
                {
                    // A stripped tile is still occupied. Leave this cursor
                    // and layer available for a fresh tool and permission
                    // check without crediting a removal or advancing the pass.
                    if (Main.netMode == 1) state.HasUnconfirmedWork = true;
                }
                else if (state.PendingHandReleased)
                {
                    // An optimistic effect only releases this hand. Wait on
                    // the shared terrain ledger before replacing the body.
                    state.HasUnconfirmedWork = true;
                    order.Changed = true;
                }
                else if (!changed)
                {
                    if (state.Result.State == "unconfirmed" && (state.Work.Hand.SentToWorld || ConstructionPlacement(state.Work)))
                    { End("未能确认本次原版操作，已停止施工。"); return; }
                    if (RecoverConstructionHand(actor,state)) return;
                }
                else order.Changed = true;
                if (changed || state.PendingHandReleased)
                {
                    order.ResumeTravel();
                    order.Frontier?.Changed(state);
                }
                state.Result = null;
                state.PendingHandReleased = false;
                state.Work = null;
                SetTaskTravel(actor,null);
            }
            if (site.Completed)
            {
                // A successful placement may already have released the
                // planning cursor while its native animation still owns use.
                if (actor.TaskWorldHand != null && !FreeHand(actor.Body)) return;
                if (BeginConstructionExit(step,state)) return;
                EndTask(actor,step.Job,"succeeded",site.Blue == null ? "整片红图已拆除。" : "整份蓝图已搭建完成。");
                return;
            }
            if (state.Work != null)
            {
                var work = state.Work;
                if (work.Hand != null)
                {
                    // A staged but never usable hand cannot pin an activity
                    // forever. Submitted native uses still own their tail.
                    if (Main.GameUpdateCount - work.Hand.StagedAt > 600)
                    {
                        if (work.Hand.Submitted) End("未能确认本次用物，已停止施工。");
                        else { CancelWorldUse(step); SkipConstructionWork(step,state,ConstructionGap.Reach); }
                    }
                    return;
                }
                var advance = AdvanceWorldUse(step,work,state.MaterialType,0);
                BindBlueprintHand(step,state);
                CheckConstructionStep(step,state,advance);
                return;
            }
            if (!HasTaskSearchGrant(actor)) return;
            // Step off the excavation while the floor is still continuous.
            // The same move can become impossible after clearing both sides.
            if (site.Red != null && order.Span == 0 && order.Column == 0 && order.Exit?.Landed != true &&
                TryLeaveFooting(actor,state)) return;
            // Read at most a single page and a bounded prefix per granted
            // planning turn. A stopped job has no watcher of its own.
            for (int budget = site.Red != null ? 96 : 16; budget > 0; budget--)
            {
                Point point;
                if (site.Red != null)
                {
                    if (order.Span >= site.Red.Spans.Count) { FinishPass(step,state); return; }
                    if (!order.Inspect()) return;
                    var span = site.Red.Spans[order.Span];
                    point = new Point(((span.Y-site.Red.Bounds.Top)&1) == 0 ?
                        span.Left+order.Column : span.RightExclusive-1-order.Column,span.Y);
                }
                else
                {
                    if (state.PageY < 0) { FinishPass(step,state); return; }
                    // At a cold world start every layer is unresolved until
                    // the native material catalog arrives. Do not read and
                    // sort page after page just to discard all their cells.
                    if (state.Cells == null && !site.CatalogReady)
                    {
                        if (!order.Waiting.HasValue) order.Waiting = Main.GameUpdateCount;
                        if (Main.GameUpdateCount - order.Waiting.Value >= 600)
                            End("材料信息尚未就绪，已停止施工。");
                        return;
                    }
                    int stride = BuildFrontier.PageWidth(state);
                    if (order.Side == 0)
                    {
                        ChooseBuildEdge(actor,state);
                        state.PageX = order.Side < 0 ? (state.View.Width-1)/stride*stride : 0;
                    }
                    if (state.Cells == null)
                    {
                        var read = ReadBlueprintPage(state);
                        if (read != null)
                        {
                            if (!order.Waiting.HasValue) order.Waiting = Main.GameUpdateCount;
                            if (read.State != "waiting" || Main.GameUpdateCount - order.Waiting.Value >= 600)
                                End("无法读取蓝图区块，已停止施工。");
                            return;
                        }
                        order.Waiting = null;
                    }
                    if (state.Index < 0)
                    {
                        ActorTileReach(actor.Body).GetRanges(out int rx,out int ry);
                        state.Index = order.Frontier.Take(state,actor.Body,rx+actor.Body.blockRange,ry+actor.Body.blockRange);
                    }
                    if (state.Index < 0)
                    {
                        state.Cells = null;
                        order.Frontier = null;
                        state.Index = 0;
                        state.PageX += order.Side*stride;
                        if (state.PageX < 0 || state.PageX >= state.View.Width)
                        {
                            state.PageX = order.Side < 0 ? (state.View.Width-1)/stride*stride : 0;
                            state.PageY -= 64;
                        }
                        return;
                    }
                    var cell = state.Cells[state.Index];
                    point = new Point(state.X+cell.X,state.Y+cell.Y);
                }
#if DEBUG
                if (site.Red == null) order.Inspected++;
#endif
                if (!CompanionNativeContact.Loaded(point.X,point.Y))
                {
                    // A failed section request is shared by many cells.
                    // Keep reading known cells and retry on the next pass.
                    int section = TerrainKey(Netplay.GetSectionX(point.X),Netplay.GetSectionY(point.Y));
                    if (order.TimedOutSection != section && !TerrainDependencyExhausted(actor,point))
                    {
                        state.Awaiting = point;
                        RegisterSharedTerrainDependency(actor,point);
                        if (!order.Waiting.HasValue) order.Waiting = Main.GameUpdateCount;
                        if (Main.GameUpdateCount - order.Waiting.Value < 90) return;
                        order.TimedOutSection = section;
                    }
                    order.Gaps |= ConstructionGap.Unknown;
                    order.Next(state);
                    continue;
                }
                state.Awaiting = null;
                if (CompanionZones.Current.Has(point.X,point.Y,ZoneKind.Build))
                {
                    order.Gaps |= ConstructionGap.Zone;
                    order.Next(state);
                    continue;
                }
                var result = PlanConstructionCell(step,state,point);
                if (result != null)
                {
                    if (result.Reason == "local-search") return;
                    CheckConstructionStep(step,state,result);
                    // Only one hand or movement decision per turn. Pure
                    // missing-supply skips can share the remaining budget.
                    if (state.Work != null || actor.TaskWorldHand != null) return;
                }
                else order.Next(state);
            }
        }

        private void FinishPass(TaskExecution step, BlueprintWork state)
        {
            var order = state.Order;
            long progress = order.Site.Progress().Done;
            if (RetryDeferredFooting(step.Actor,state,progress)) return;
            bool occupied = (order.Gaps & (SharedSupport | ConstructionGap.Occupied)) != 0;
            if (order.Exit?.Landed == true && !order.Changed && !occupied)
            {
                EndTask(step.Actor,step.Job,"partial",RemainingWork(order,state.HasUnconfirmedWork));
                return;
            }
            if (order.Changed || order.LastProgress >= 0 && progress > order.LastProgress)
            {
                if (order.LastProgress >= 0 && progress > order.LastProgress) order.ResumeTravel();
                order.Changed = false;
                order.Verifying = null;
            }
            else
            {
                // Someone hitting the last chair, a falling block or a
                // delayed proof does not mean this region is clear.
                if (!order.Verifying.HasValue) order.Verifying = Main.GameUpdateCount;
                bool busy = occupied || (order.Gaps & ConstructionGap.Busy) != 0;
                bool verifying = state.HasUnconfirmedWork || order.Gaps == ConstructionGap.None;
                if ((!busy && !verifying) || Main.GameUpdateCount - order.Verifying.Value >= (busy ? 420u : 180u))
                {
                    if (PreferOutsideBank(step.Actor,order))
                    {
                        order.Span = order.Column = 0;
                        order.Verifying = null;
                        return;
                    }
                    if (order.Exit?.Landed != true && TryLeaveFooting(step.Actor,state)) return;
                    if (BeginConstructionExit(step,state)) return;
                    EndTask(step.Actor,step.Job,"partial",RemainingWork(order,state.HasUnconfirmedWork));
                    return;
                }
                // Only a pass without progress asks the owner to move.
                // Whole-region rescans share this single local notice.
                if (!order.WarnedAboutSupport && (order.Gaps & SharedSupport)!=0)
                {
                    order.WarnedAboutSupport=true;
                    string prompt=(order.Gaps & ConstructionGap.OwnerFeet)!=0 ? "请先离开脚下的待拆方块，我会等一会儿。" :
                        (order.Gaps & ConstructionGap.OwnerHook)!=0 ? "请先松开待拆方块上的抓钩，我会等一会儿。" :
                        "还有人需要这处落脚点或抓点，我会等一会儿。";
                    Main.NewText(step.Actor.Body.name + " · " + prompt);
                }
                step.Job.NextTick = Main.GameUpdateCount + 15;
            }
            order.LastProgress = progress;
            order.Gaps = ConstructionGap.None;
            order.Span = order.Column = 0;
            int stride = state.View == null ? 1 : BuildFrontier.PageWidth(state);
            order.ConflictingSupport = null;
            order.TimedOutSection = -1;
            state.PageX = order.Side < 0 ? (state.View.Width-1)/stride*stride : 0;
            state.PageY = state.View == null ? 0 : (state.View.Height - 1)/64*64;
            state.HasUnconfirmedWork = false;
        }

        private static string RemainingWork(ConstructionOrder order, bool pending)
        {
            var gaps = order.Gaps;
            string reason = "";
            void Add(string text) => reason += (reason.Length == 0 ? "" : "、") + text;
            if ((gaps & ConstructionGap.Supplies) != 0) Add("缺少材料或工具");
            if ((gaps & ConstructionGap.MossStone) != 0) Add("空格种苔藓需要石块");
            if ((gaps & ConstructionGap.Paint) != 0) Add("现有颜料或涂料受背包选用限制");
            if ((gaps & ConstructionGap.Unresolved) != 0) Add("部分图层暂时无法识别");
            if ((gaps & ConstructionGap.Tool) != 0) Add("缺少合适的拆除工具或镐力不足");
            if ((gaps & ConstructionGap.Reach) != 0) Add("够不到或无法操作");
            if ((gaps & ConstructionGap.Support) != 0) Add("未找到可用的放置支撑");
            if ((gaps & ConstructionGap.Shape) != 0) Add("物件状态或施工条件不符");
            if ((gaps & ConstructionGap.Zone) != 0) Add("受到禁区限制");
            if ((gaps & ConstructionGap.Busy) != 0) Add("还有其他人在施工");
            if ((gaps & ConstructionGap.Occupied) != 0)
                Add(order.Site.Red!=null ? "有人正在经过待拆位置" : "有人或生物挡住了放置位置");
            if ((gaps & ConstructionGap.OwnerFeet) != 0) Add("你正站在需要拆除的方块上，请先让开");
            if ((gaps & ConstructionGap.OtherFeet) != 0) Add("其他玩家或队友正站在需要拆除的方块上");
            if ((gaps & ConstructionGap.OwnerHook) != 0) Add("你的抓钩正挂在需要拆除的方块上");
            if ((gaps & ConstructionGap.OtherHook) != 0) Add("其他玩家或队友的抓钩正挂在需要拆除的方块上");
            if ((gaps & ConstructionGap.Reserved) != 0) Add("队友需要保留落脚点或抓点");
            if ((gaps & ConstructionGap.OwnLanding) != 0) Add("无法确认拆除后的安全落点");
            if ((gaps & ConstructionGap.OwnHook) != 0) Add("施工队友还需使用这个抓点");
            if ((gaps & ConstructionGap.Stance) != 0) Add("没找到能安全施工的位置");
            if ((gaps & ConstructionGap.Route) != 0) Add("未能抵达施工位置");
            if ((gaps & ConstructionGap.Refused) != 0) Add("部分材料无法放下");
            if (pending || (gaps & ConstructionGap.Unknown) != 0 || reason.Length == 0) Add("部分地形或操作结果尚未确认");
            // Report the existing whole-projection layer counts only when
            // every range is current. Native presses are not progress.
            var site = order.Site;
            if (!pending && site.Blue != null && site.Source.TaskProjectionHasKnownDifference(site.Blue))
            {
                var progress = site.Progress();
                return "本次施工结束，已搭建 " + progress.Done + " / " + progress.Total + "。" + reason + "。";
            }
            return "本次施工结束，" + reason + "。";
        }

        private static void SkipConstructionLayer(BlueprintWork state, ConstructionGap gap)
        {
            var order = state.Order;
            order.Gaps |= gap;
            if (order.Frontier != null) order.Frontier.Defer(state.Cells[state.Index],gap);
            if (order.Layer == 0 || (order.Excluded & order.Layer) != 0) order.Next(state);
            else order.Excluded |= order.Layer;
        }

        private void SkipConstructionWork(TaskExecution step, BlueprintWork state, ConstructionGap gap)
        {
            state.Work = null;
            SetTaskTravel(step.Actor,null);
            SkipConstructionLayer(state,gap);
        }

        private void CheckConstructionStep(TaskExecution step, BlueprintWork state, CompanionTaskOutcome result)
        {
            var work = state.Work;
            if (work?.Hand != null) return;
            // An accepted jump can be between takeoff and landing for many
            // planning turns. Keep this same cell and destination during the
            // action or its local retry, within the original travel allowance.
            bool moving = result.Reason == "native_action" || result.Reason == "route_recovery" ||
                result.Reason == "waiting_for_world" || result.Reason == "temporary_control";
            if (work != null && (result.State == "running" || moving))
            {
                ObserveConstructionTravel(step.Actor,state,work);
                if (Main.GameUpdateCount-(work.AdvancedAt ?? work.Started.Value) < 300) return;
                if (ConstructionTravelPending(result.Reason)) return;
                state.Order.Stall(step.Actor,work);
                SkipConstructionWork(step,state,ConstructionGap.Route);
                return;
            }
            var gap = result.Reason == "occupied" ? ConstructionGap.Busy :
                result.Reason == "body-occupied" ? ConstructionGap.Occupied :
                result.Reason == "support" ? ConstructionGap.Support :
                result.Reason == "moss-stone" ? ConstructionGap.MossStone :
                result.Reason == "paint-unavailable" ? ConstructionGap.Paint :
                result.Reason == "route-stalled" ? ConstructionGap.Route :
                result.Reason == "stance" || work?.Arrival != null && moving ? ConstructionGap.Stance :
                result.Reason == "placement-refused" ? ConstructionGap.Refused :
                result.Reason == "zone" ? ConstructionGap.Zone :
                result.Reason == "demolition-tool" ? ConstructionGap.Tool :
                moving ? ConstructionGap.Reach : result.State == "waiting" ? ConstructionGap.Supplies :
                result.State == "blocked" ? ConstructionGap.Shape : ConstructionGap.Reach;
            // A bystander can enter the landing column after dispatch.
            // Release this trip, but let the ordinary bounded occupancy
            // pass recheck it even if this was the last job in the region.
            if (gap==ConstructionGap.Reach) gap=RemovalGap(step.Actor.Body,work);
            SkipConstructionWork(step,state,gap);
        }

        private static ConstructionGap RemovalGap(Player body,WorldUse work) =>
            work?.Removal?.Region!=null && work.Operation=="mine" &&
            CheckReservedFooting(work.Removal.Bounds,body,out var reason) ? reason : ConstructionGap.Reach;

        private CompanionTaskOutcome PlanConstructionCell(TaskExecution step, BlueprintWork state, Point point)
        {
            var order = state.Order;
            var site = order.Site;
            int x = point.X, y = point.Y;
            var source = state.Owner;
            ushort pending = source.PendingTaskBuildLayers(x,y);
            if (pending != 0) state.HasUnconfirmedWork = true;
            order.Layer = 0;
            if (site.Red != null)
            {
                if (HostBlueprint.DemolitionLayers(Main.tile[x,y]) == 0) return null;
                if (source.PlanCrewDemolition(site.Red,x,y,order.Excluded,out var removal,step.Actor.Body,out var reason))
                    return PlanRemoval(step,state,removal);
                if (reason!=ConstructionGap.None) order.Gaps |= reason;
                else if (pending == 0 && order.Excluded == 0) order.Gaps |= ConstructionGap.Shape;
                return null;
            }
            var raw = state.Cells[state.Index];
            bool mossBase = HostBlueprint.CompanionMaterial.MossBase(raw,Main.tile[x,y]);
            if (source.RemoveConflictsEnabled && source.TryBlueDemolition(site.Blue,raw,state.Objects,order.Excluded,out var conflict))
                return PlanRemoval(step,state,conflict);
            var cell = site.Actionable(raw,state.Objects,(ushort)(order.Excluded | pending),out bool unknown);
            if (unknown) order.Gaps |= ConstructionGap.Unresolved;
            var tile = new TileFact(Main.tile[x,y]);
            bool wall = (cell.Layers & CaptureLayer.Wall) != 0;
            bool block = (cell.Layers & CaptureLayer.Tile) != 0;
            if (wall && tile.Wall == 0)
            {
                order.Layer = HostBlueprint.TaskWallBody;
                return PrepareBlueprintWork(step,state,point,tile,"place_wall",null,
                    material:new HostBlueprint.CompanionMaterial(source,step.Actor.Body,cell,wall:true));
            }
            bool single = cell.ObjectId == 0 || block && source.CompanionPlatform(cell,state.Objects);
            if (block && !single && !state.MatchedObjects.Contains(cell.ObjectId))
            {
                order.Layer = HostBlueprint.TaskTileBody;
                if (!source.TaskSameBody(site.Blue,cell,state.Objects,HostBlueprint.TaskTileBody))
                {
                    var obj = PrepareBlueprintObject(step,state,cell);
                    if (obj != null) return obj;
                }
                state.MatchedObjects.Add(cell.ObjectId);
            }
            if (block && (!tile.Active || mossBase) && single && !cell.UnreliableObject)
            {
                order.Layer = HostBlueprint.TaskTileBody;
                cell.ObjectId = 0;
                if (!tile.Active && cell.TileType<Main.tileMoss.Length && Main.tileMoss[cell.TileType]) return PrepareMossBase(step,state,point,tile,cell);
                return PrepareBlueprintWork(step,state,point,tile,"place_tile",null,
                    facing:cell.TileType == TileID.MinecartTrack ? BlueprintTrackMirror.Facing(cell.FrameX) : 0,
                    material:new HostBlueprint.CompanionMaterial(source,step.Actor.Body,cell));
            }
            bool sameTile = block && tile.Active && source.TaskSameBody(site.Blue,cell,state.Objects,HostBlueprint.TaskTileBody);
            bool sameWall = wall && tile.Wall != 0 && source.TaskSameBody(site.Blue,cell,state.Objects,HostBlueprint.TaskWallBody);
            if (block && tile.Active && !sameTile &&
                UnderFoot(new BlueprintProjectionBounds(x,y,1,1),step.Actor.Body,CompanionNativeContact.Feet(step.Actor.Body)) &&
                site.ConflictingSupport(cell,state.Objects)) order.ConflictingSupport = point;
            if (block && !sameTile || wall && !sameWall) order.Gaps |= ConstructionGap.Shape;
            if (sameTile && single && cell.TileType == TileID.MinecartTrack &&
                PlanTrackShape(step,state,point,tile,cell,out var track)) return track;
            if (sameTile && single && (tile.Slope != cell.Slope || tile.Half != cell.HalfBrick))
            {
                order.Layer = HostBlueprint.TaskTileBody;
                if (++state.ShapePulses > 8) return TaskOutcome("blocked","原版锤形未达到投影要求。");
                return PrepareBlueprintWork(step,state,point,tile,"hammer",item => item.hammer > 0 && item.pick == 0 && !Main.tileHammer[tile.Type] && !(item.axe > 0 && Main.tileAxe[tile.Type]));
            }
            int wire = (cell.Layers & CaptureLayer.Wire) == 0 ? 0 : cell.Wires & ~tile.Wires;
            if (wire != 0)
            {
                int bit = wire & -wire;
                order.Layer = (ushort)(bit << 4);
                int tool = bit == 1 ? ItemID.Wrench : bit == 2 ? ItemID.BlueWrench : bit == 4 ? ItemID.GreenWrench : ItemID.YellowWrench;
                return PrepareBlueprintWork(step,state,point,tile,"place_wire",item => item.type == tool);
            }
            if ((cell.Layers & CaptureLayer.Actuator) != 0)
            {
                order.Layer = HostBlueprint.TaskActuator;
                if (cell.Actuator && !tile.Actuator)
                    return PrepareBlueprintWork(step,state,point,tile,"place_actuator",item => item.type == ItemID.Actuator);
                if (tile.Actuator && cell.Inactive != tile.Inactive)
                    return PrepareBlueprintWork(step,state,point,tile,"actuate",item => item.type == ItemID.ActuationRod);
            }
            if (sameTile || sameWall)
            {
                order.Layer = (ushort)((sameTile ? 1 : 0) | (sameWall ? 2 : 0));
                var appearance = new BlueprintConstructionSelection(order.Layer,0,0).Apply(cell);
                return BlueprintDecoration(step,state,point,appearance,tile);
            }
            return null;
        }

        private CompanionTaskOutcome PlanRemoval(TaskExecution step, BlueprintWork state, HostBlueprint.DemolitionTarget target)
        {
            state.Order.Layer = target.Layer;
            var actor = step.Actor;
            int slot = RemovalSlot(actor,state.Owner,target,out bool reachable);
            if (slot < 0) return TaskOutcome("blocked","缺少合适的拆除工具。",reason:"demolition-tool");
            if (state.Order.Exit?.Landed == true && (!reachable || !ActorTileReachReady(actor.Body)))
                return TaskOutcome("failed","不在工地出口的操作范围内。");
            if (target.Region!=null && target.Operation=="mine" && AdvanceAlongSupport(actor,state,new Point(target.X,target.Y)))
                return TaskOutcome("running","正在移到下一个落脚点。",reason:"local-search");
            if (!reachable && target.Region != null && state.Order.Excluded == 0)
            {
                if (LocalRemoval(actor,state,target.Layer,slot,null,out var nearby,out bool pending)) target = nearby;
                else if (pending) return TaskOutcome("running","正在查看附近可拆的部分。",reason:"local-search");
                else target=ExposedWorkEdge(step,state,target,slot);
            }
            state.Order.LocalCursor = 0;
            var work = state.Work = RemovalWork(step,state,target,slot);
            state.MaterialType = work.Selected.type;
            var result = AdvanceWorldUse(step,work,state.MaterialType,0);
            BindBlueprintHand(step,state);
            return result;
        }

        // On a two-thick stair the first cell in scan order can be
        // shielded from the hook by the next row. Aim at the exposed face
        // itself, so a hanging hand and the original order agree on what
        // to cut. This is a tool-checked neighbour, never a dig for access
        // outside the selection. The outer cursor stays with the buried tile.
        private HostBlueprint.DemolitionTarget ExposedWorkEdge(TaskExecution step,BlueprintWork state,
            HostBlueprint.DemolitionTarget target,int slot)
        {
            var body=step.Actor.Body;
            int y=target.Y;
            var mobility=step.Actor.Mobility.Observed;
            if (target.Operation!="mine" || target.Bounds.Width!=1 || target.Bounds.Height!=1 ||
                body.gravDir!=1 || body.mount.Active || !mobility.Ready || mobility.HookRange<=0 ||
                body.Bottom.Y-y*16<=CompanionRouteGrid.JumpRise(mobility) ||
                CompanionRouteGrid.Classify(target.X,y+1)!=CompanionRouteGrid.Solid) return target;
            for (int probe=0;probe<3;probe++)
            {
                // When both sides end here, the underside directly below
                // the first tile can shield it from every upward shot.
                int x=target.X+(probe==0 ? -1 : probe==1 ? 1 : 0);
                if (probe==2) y++;
                if (!state.Order.Inspect()) break;
                if (!target.Region.Contains(x,y) || CompanionRouteGrid.Classify(x,y)!=CompanionRouteGrid.Solid ||
                    CompanionRouteGrid.Classify(x,y+1)!=CompanionRouteGrid.Air ||
                    !state.Owner.TryCrewDemolition(target.Region,x,y,(ushort)~target.Layer,out var next,body) ||
                    next.Bounds.Width!=1 || next.Bounds.Height!=1 || next.Operation!="mine" ||
                    !state.Owner.DemolitionTool(next,body,body.inventory[slot])) continue;
                var work=RemovalWork(step,state,next,slot);
                if (ConstructionPermitted(work) && !ConstructionOccupied(step.Actor,work,state.Owner)) return next;
            }
            return target;
        }

        private int RemovalSlot(Actor actor,HostBlueprint source,HostBlueprint.DemolitionTarget target,out bool reachable)
        {
            int slot = -1, best = int.MaxValue;
            reachable = false;
            var body = actor.Body;
            var range = ActorTileReach(body);
            for (int i = 0; i < CompanionBehavior.MainInventorySlots; i++)
            {
                var item = body.inventory[i];
                if (!source.DemolitionTool(target,body,item) ||
                    !SupplyAdmitted(actor,body.inventory,0,i,ownsSelected:i==body.selectedItem)) continue;
                bool here = body.IsInTileInteractionRange(target.X,target.Y,range,ConstructionReach(body,item,target.Operation));
                int cost = HostBlueprint.DemolitionInterval(body,item,target) * HostBlueprint.DemolitionHits(body,item,target);
                if (reachable && !here || reachable == here && cost >= best) continue;
                slot = i;
                best = cost;
                reachable = here;
            }
            return slot;
        }

        private static WorldUse RemovalWork(TaskExecution step, BlueprintWork state, HostBlueprint.DemolitionTarget target,int slot)
        {
            var bounds = target.Bounds;
            var work = new WorldUse
            {
                Point = new Point(target.X,target.Y), Before = new TileFact(Main.tile[target.X,target.Y]),
                Operation = target.Operation, Removal = target, Placement = new Rectangle(bounds.Left,bounds.Top,bounds.Width,bounds.Height),
                BlueprintPrediction = state.Owner.BindDemolitionPrediction(target,step.AttemptId,step.Actor.Body)
            };
            PinConstructionSource(work,step.Actor,slot);
            return work;
        }
    }
}
