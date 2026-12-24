using System;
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
        private sealed class ConstructionExit
        {
            internal Vector2 Landing;
            internal uint Started;
            internal bool Returning, Offered, Recovering, Invalid, Landed;
            internal Point StepCell;
            internal Tile Step;
            internal ushort Backdrop;
            internal TileFact Placed;
            internal HostBlueprint.TemporaryStepWatch Watch;
            internal bool Confirmed;
            internal byte[] Prediction;

            // The primary stream can acknowledge the prediction and then
            // replace it before the next body update. Only one matching edit
            // belongs to this hand. A failed mining hit is not a removal.
            internal void ObserveEdit(byte[] data,int start,int length,bool firstEcho)
            {
                if (Prediction==null || Invalid) return;
                int offset = data[start]==MessageID.TileManipulation && length>=9 ? 2 :
                    data[start]==MessageID.PlaceObject && length>=12 ? 1 : 0;
                if (offset==0 || BitConverter.ToInt16(data,start+offset)!=StepCell.X ||
                    BitConverter.ToInt16(data,start+offset+2)!=StepCell.Y) return;
                int edit = offset==1 ? 1 : data[start+1];
                if (edit==0 || edit==4 || edit==20) { Invalid = BitConverter.ToInt16(data,start+6)==0; return; }
                if (edit!=1 && edit!=21) return;
                if (!firstEcho || Prediction.Length!=length+2) { Invalid=true; return; }
                for (int i=0;i<length;i++)
                    if (data[start+i]!=Prediction[i+2]) { Invalid=true; return; }
            }
        }

        // Only automatic removals call this guard. Manual aiming and all
        // player movement remain independent of a crew's standing places.
        internal static bool ProtectsConstructionFooting(BlueprintProjectionBounds bounds) =>
            ReservedConstructionFooting(bounds,null);

        internal static bool ReservedConstructionFooting(BlueprintProjectionBounds bounds, Player worker)
        {
            var host = CompanionHooks.ConstructionHost;
            if (host == null) return false;
            foreach (var actor in host.actors.Values)
            {
                var order = OrderOf(actor);
                if (order == null || actor.Body.dead || !actor.Body.active) continue;
                var body = actor.Body;
                bool self = body == worker && order.Site.Red != null && bounds.Width == 1 && bounds.Height == 1;
                if (UnderFoot(bounds,body,CompanionNativeContact.Feet(body)) &&
                        (!self || SharedFooting(body,bounds) || !CanDropFromWork(body,bounds)) ||
                    actor.TaskTravel is TaskTravel travel && !travel.LocalHold && UnderFoot(bounds,body,travel.Feet)) return true;
                if (order.Exit is ConstructionExit exit &&
                    (exit.Offered && !exit.Recovering && bounds.Contains(exit.StepCell.X,exit.StepCell.Y) ||
                     body.Bottom.Y > exit.Landing.Y+1 && UnderFoot(bounds,body,exit.Landing))) return true;
            }
            return false;
        }

        // A worker may mine its own last foothold over a known survivable
        // landing. Check only the few columns actually under the body, never
        // edit the world to simulate a break. The native fall keeps its damage.
        private static bool CanDropFromWork(Player body,BlueprintProjectionBounds removed)
        {
            if (body.gravDir!=1 || body.stoned || Math.Abs(body.velocity.X)>1f || body.statLife<=0) return false;
            // A live, item-capable hover supports itself even above an
            // unobserved abyss. Owning a mount item never grants this.
            if (body.mount.Active && body.mount.Type!=MountID.Drill && !MountID.Sets.DontHoldItems[body.mount.Type] &&
                CompanionMobilityGeometry.StableHoverNear(body,body.Bottom,followInAir:true)) return true;
            int left=body.Hitbox.Left/16, right=(body.Hitbox.Right-1)/16;
            for (int y=removed.Top;y<=removed.Top+CompanionFallSafety.UnboundedDrop;y++)
            {
                bool floor=false;
                for (int x=left;x<=right;x++)
                {
                    if (removed.Contains(x,y)) continue;
                    var kind=CompanionRouteGrid.Classify(x,y);
                    if (kind==CompanionRouteGrid.Unknown || CompanionZones.Current.Has(x,y,ZoneKind.Move)) return false;
                    var tile=Main.tile[x,y];
                    if (tile.liquid!=0 && (tile.shimmer() || tile.lava() && !body.lavaImmune)) return false;
                    if (kind==CompanionRouteGrid.Air) continue;
                    if (tile.halfBrick() || tile.slope()!=0 || Main.tileSand[tile.type]) return false;
                    floor=true;
                }
                if (floor)
                {
                    var landing=new Vector2(body.position.X,y*16-body.height);
                    return CompanionFallSafety.LandingLoss(body,landing,Math.Min(body.fallStart,(int)(body.position.Y/16)))<body.statLife;
                }
            }
            return false;
        }

        private static bool UnderFoot(BlueprintProjectionBounds bounds, Player body, Vector2 feet)
        {
            int row = (int)Math.Floor((feet.Y + body.gravDir*.5f)/16f);
            return bounds.Top <= row && row < bounds.Bottom && bounds.Left*16 < feet.X + body.width*.5f &&
                bounds.Right*16 > feet.X - body.width*.5f;
        }

        private static bool SharedFooting(Player body,BlueprintProjectionBounds bounds)
        {
            foreach (var other in Main.player)
                if (other != null && other != body && other.active && !other.dead &&
                    UnderFoot(bounds,other,CompanionNativeContact.Feet(other))) return true;
            return false;
        }

        private static bool WaitingToLeaveFooting(Actor actor,TaskTravel travel,uint start)
        {
            if (travel==null || Main.GameUpdateCount-start>=180) return false;
            if (travel.Temporary) return true;
            // A mount request is not proof. Only the active ride can
            // replace this foothold, and the hand checks it again.
            if (travel.BoardForWork)
            {
                var native=actor.Mobility;
                return !actor.Body.mount.Active && Main.GameUpdateCount-start<30 &&
                    !(native.Action==CompanionMovementActivation.QuickMount && native.Started>=start &&
                        native.Result==CompanionMobilityResult.Rejected);
            }
            return !travel.Arrived || !StableTaskArrival(travel);
        }

        // Step clear of a selected floor before breaking the approach,
        // or expose a blue replacement after the other work is exhausted.
        // Only use a continuous known floor. Never chase each new support.
        private bool TryLeaveFooting(Actor actor, BlueprintWork state)
        {
            var order = state.Order;
            var red = order.Site.Red;
            var body = actor.Body;
            if (order.TriedSide || red == null && !order.ConflictingSupport.HasValue || body.gravDir != 1 || body.mount.Active ||
                !CompanionNativeContact.ObservedSupport(body)) return false;
            int row = (int)Math.Round(body.Bottom.Y/16f);
            int left = body.Hitbox.Left/16, right = (body.Hitbox.Right-1)/16;
            // Correct blue floor beside the obstructing support remains a
            // valid destination, even halfway across a very wide projection.
            bool Selected(int x) => red != null ? red.Contains(x,row) : x >= left && x <= right;
            int support=-1;
            for (int x=left;x<=right;x++)
                if (Selected(x) && CompanionNativeContact.Loaded(x,row) && Main.tile[x,row].nactive() &&
                    !CompanionZones.Current.Has(x,row,ZoneKind.Build) &&
                    (red != null ? !order.Site.Source.BlueProtects(x,row) : order.ConflictingSupport.Value == new Point(x,row)))
                    support=x;
            if (support<0) return false;
            bool Start(TaskTravel travel)
            {
                SetTaskTravel(actor,travel);
                order.TriedSide=true;
                order.MovingAside=Main.GameUpdateCount;
                order.Span=order.Column=0;
                if (red == null)
                {
                    order.Side=0;
                    state.PageY=(state.View.Height-1)/64*64;
                }
                order.Gaps=ConstructionGap.None;
                order.Verifying=null;
                return true;
            }
            for (int side=1;side>=-1;side-=2)
            {
                var here = body.position;
                for (int distance=1;distance<=5;distance++)
                {
                    var delta = new Vector2(side*16,0);
                    if (!CompanionNativeContact.TryMove(body,here,delta,CompanionNativeContact.PlatformContact.Geometry(true),false,out var move) ||
                        move.Position != here+delta || CompanionZoneMotion.Enters(body,here,move.Position) ||
                        !CompanionNativeContact.Supported(body,move.Position)) break;
                    here = move.Position;
                    if (distance < 2) continue;
                    bool outside = true;
                    for (int x=left-1;x<=right+1;x++)
                        if (Selected(x+side*distance)) outside = false;
                    if (!outside) continue;
                    return Start(new TaskTravel { Feet=body.Bottom + new Vector2(side*distance*16,0), Name="工地侧面" });
                }
            }
            // No level bank. If a real fall would be unsafe, board once
            // while still supported and restart the normal red scan. Never
            // move off the edge merely because a mount was found in a slot.
            var bounds=new BlueprintProjectionBounds(support,row,1,1);
            if (red==null || CanDropFromWork(body,bounds) || SharedFooting(body,bounds) ||
                CompanionZoneMotion.AtFeet(body,body.Bottom) ||
                !CompanionNavigator.WorkMount(body,actor.Mobility.Observed).Valid) return false;
            return Start(new TaskTravel { Feet=body.Bottom,Name="作业地点",AirWork=true,BoardForWork=true });
        }

        // A stable upper landing remains the exit even when the operator
        // walks away. Do not infer an exit from a falling or airborne body.
        private void ObserveConstructionExit(Actor actor, ConstructionOrder order)
        {
            var body = actor.Body;
            // A mined ledge is no longer a return destination. Do not ask
            // the navigator to hover at a vanished landing or rebuild it.
            if (order.Exit is ConstructionExit previous && !previous.Offered && !previous.Landed &&
                SelectedLanding(body,order.Site.Red,previous.Landing) &&
                !CompanionNativeContact.Supported(body,CompanionNativeContact.TopLeft(body,previous.Landing)))
                order.Exit=null;
            if (body.gravDir != 1 || actor.TaskTravel?.Temporary == true || order.Exit?.Landed == true ||
                order.Exit != null && (body.Bottom.Y >= order.Exit.Landing.Y-1 ||
                    Math.Abs(body.velocity.X) > 1.25f || Math.Abs(body.velocity.Y) > 1.25f ||
                    order.Exit.Landing.Y <= order.Site.Red.Bounds.Top*16 && !SelectedLanding(body,order.Site.Red,order.Exit.Landing)) ||
                !CompanionNativeContact.ObservedSupport(body)) return;
            var landing = body.Bottom;
            if (order.Exit == null && owner != null && owner.active && !owner.dead && owner.gravDir == 1 &&
                owner.Bottom.Y+16 < landing.Y &&
                Math.Abs(owner.Bottom.X-landing.X)<=10*16 && CompanionNativeContact.ObservedSupport(owner) &&
                !CompanionZoneMotion.AtFeet(body,owner.Bottom) &&
                (owner.Bottom.Y >= landing.Y-12*16 || actor.Behavior.Navigator.DirectBankFlight(body,actor.Mobility,owner.Bottom)))
                landing = owner.Bottom;
            order.Exit = new ConstructionExit { Landing=landing };
            PreferOutsideBank(actor,order);
        }

        private static bool SelectedLanding(Player body, RedRegion red, Vector2 feet)
        {
            int y = (int)Math.Floor((feet.Y+.5f)/16);
            int left = (int)Math.Floor((feet.X-body.width*.5f)/16);
            int end = (int)Math.Ceiling((feet.X+body.width*.5f)/16);
            for (int x=left;x<end;x++) if (red.Contains(x,y)) return true;
            return false;
        }

        // Do not reserve a column in the excavation if the same upper
        // floor has a reachable, permanent lip. Only check at acquisition
        // and on exhaustion, when a previously buried opening may be clear.
        private static bool PreferOutsideBank(Actor actor, ConstructionOrder order)
        {
            var exit = order.Exit;
            var body = actor.Body;
            if (exit == null || exit.Landed || exit.Offered || body.Bottom.Y < exit.Landing.Y ||
                !CompanionNativeContact.ObservedSupport(body)) return false;
            var red = order.Site.Red;
            int y = (int)Math.Floor((exit.Landing.Y+.5f)/16);
            int x = (int)(exit.Landing.X/16);
            if (!SelectedLanding(body,red,exit.Landing)) return false;
            int probes = 0;
            for (int d=1;d<=24;d++)
                for (int side=1;side>=-1;side-=2)
                {
                    int candidate = x + side*d;
                    if (red.Contains(candidate,y) || !CompanionNativeContact.Loaded(candidate,y) ||
                        !Main.tile[candidate,y].nactive()) continue;
                    // Feet over the outer seam still overlap the receiving
                    // tile, without claiming the adjacent selected column.
                    var bank = new Vector2(candidate*16+8+side*8,y*16);
                    if (SelectedLanding(body,red,bank)) continue;
                    if (++probes > 4) return false;
                    if (!actor.Behavior.Navigator.DirectBankFlight(body,actor.Mobility,bank)) continue;
                    exit.Landing = bank;
                    return true;
                }
            return false;
        }

        // Natural completion and partial exhaustion both withdraw before
        // resuming follow. Explicit stop never initiates new construction.
        private bool BeginConstructionExit(TaskExecution step, BlueprintWork state)
        {
            var exit = state.Order.Exit;
            var body = step.Actor.Body;
            if (exit == null || exit.Landed || body.gravDir != 1 ||
                !exit.Offered && SelectedLanding(body,state.Order.Site.Red,exit.Landing) &&
                !CompanionNativeContact.Supported(body,CompanionNativeContact.TopLeft(body,exit.Landing)) ||
                body.Bottom.Y <= exit.Landing.Y+16 && CompanionNativeContact.ObservedSupport(body) &&
                !SelectedLanding(body,state.Order.Site.Red,body.Bottom)) return false;
            if (body.Bottom.Y <= exit.Landing.Y+16 && Vector2.DistanceSquared(body.Bottom,exit.Landing) <= 16*16 &&
                CompanionNativeContact.ObservedSupport(body)) return false;
            if (state.Work?.Hand != null) CancelWorldUse(step);
            state.Work = null;
            exit.Returning = true;
            exit.Started = Main.GameUpdateCount;
            SetTaskTravel(step.Actor,new TaskTravel { Feet=exit.Landing, Name="工地出口" });
            return true;
        }

        private bool CanRecoverStep(Actor actor)
        {
            var exit = OrderOf(actor)?.Exit;
            if (exit?.Returning != true || exit.Offered) return false;
            var cell = actor.Mobility.Target.ToTileCoordinates();
            var body = actor.Body;
            ActorTileReach(body).GetRanges(out int rangeX,out int rangeY);
            for (int slot=0;slot<CompanionBehavior.MainInventorySlots;slot++)
            {
                var item = body.inventory[slot];
                if (item == null || item.IsAir || item.pick <= 0 || item.channel || item.shoot > 0 || item.consumable ||
                    !SupplyAdmitted(actor,body.inventory,0,slot,ownsSelected:slot==body.selectedItem)) continue;
                if (Math.Abs(exit.Landing.X-cell.X*16-8) <= (rangeX+item.tileBoost)*16 &&
                    cell.Y*16-exit.Landing.Y < (rangeY+item.tileBoost)*16) return true;
            }
            return false;
        }

        private bool TemporaryStepAllowed(Actor actor, Point cell)
        {
            if (!actor.Behavior.Navigator.ReturningFromSite) return !Constructing(actor);
            var order = OrderOf(actor);
            return order?.Exit?.Returning == true && !order.Exit.Recovering && !order.Recalling &&
                (order.Site.Current || order.Site.Completed) && order.Site.Source.TaskSessionCurrent &&
                !order.Site.Source.BlueProtects(cell.X,cell.Y) && order.Site.Source.PendingTaskBuildLayers(cell.X,cell.Y)==0 &&
                (!order.Exit.Offered || order.Exit.StepCell == cell && actor.Mobility.Started == Main.GameUpdateCount);
        }

        // Pin the prediction at its native placement, before sending it.
        // In single player the same join point is the PlaceThing return.
        // A later debit and echo can confirm this identity, never create one.
        internal static void CaptureTemporaryStep(Actor actor,byte[] prediction)
        {
            var state = actor.Mobility;
            var order = OrderOf(actor);
            var exit = order?.Exit;
            if (exit?.Offered!=true || state.Result!=CompanionMobilityResult.Started ||
                state.Started!=Main.GameUpdateCount || exit.StepCell!=state.Target.ToTileCoordinates()) return;
            var cell = exit.StepCell;
            var tile = Main.tile[cell.X,cell.Y];
            if (exit.Watch!=null || !order.Site.Source.TaskSessionCurrent || tile?.nactive()!=true ||
                tile.type!=state.ConstructionTile) { exit.Invalid=true; return; }
            exit.Watch = new HostBlueprint.TemporaryStepWatch(order.Site.Source,cell.X,cell.Y);
            exit.Step = tile;
            exit.Placed = new TileFact(tile);
            exit.Prediction = prediction;
        }

        private void RememberTemporaryStep(Actor actor)
        {
            var exit = OrderOf(actor)?.Exit;
            if (exit?.Offered != true || exit.StepCell != actor.Mobility.Target.ToTileCoordinates()) return;
            // StepPlaced already matched this body's actual debit, target,
            // and the primary-stream receipt when playing online.
            exit.Confirmed = true;
            if (!SameTemporaryStep(exit)) exit.Invalid=true;
        }

        private bool SameTemporaryStep(ConstructionExit exit)
        {
            int x = exit.StepCell.X, y = exit.StepCell.Y;
            var tile = exit.Step;
            return exit.Confirmed && !exit.Invalid && exit.Watch?.Current==true && tile != null &&
                CompanionNativeContact.Loaded(x,y) && ReferenceEquals(Main.tile[x,y],tile) &&
                tile.nactive() && tile.type == exit.Placed.Type && (!Main.tileFrameImportant[tile.type] ||
                    tile.frameX == exit.Placed.FrameX && tile.frameY == exit.Placed.FrameY) &&
                tile.wall == exit.Backdrop && tile.wallColor() == 0 && !tile.invisibleWall() && !tile.fullbrightWall() &&
                tile.liquid == 0 && tile.slope() == 0 && !tile.halfBrick() && tile.color() == 0 &&
                !tile.invisibleBlock() && !tile.fullbrightBlock() && !tile.actuator() && !tile.wire() && !tile.wire2() &&
                !tile.wire3() && !tile.wire4();
        }

        private void PumpConstructionExit(TaskExecution step, BlueprintWork state)
        {
            var actor = step.Actor;
            var order = state.Order;
            var exit = order.Exit;
            var cell = exit.StepCell;
            void Finish(string reason = null)
            {
                bool done = order.Site.Completed;
                if (reason == null && !done)
                {
                    // One local pass after landing. Former support is now
                    // ordinary red terrain. Never descend again to chase it.
                    exit.Returning = exit.Recovering = false;
                    exit.Landed = true;
                    order.Span = order.Column = order.Layer = order.Excluded = 0;
                    order.Changed = false;
                    order.Verifying = null;
                    state.Work = null;
                    state.Result = null;
                    state.PendingHandReleased = false;
                    SetTaskTravel(actor,null);
                    return;
                }
                string result = done ? "整片红图已拆除。" : RemainingWork(order,state.HasUnconfirmedWork);
                EndTask(actor,step.Job,done && reason==null ? "succeeded" : "partial",result + reason);
            }
            if (exit.Recovering)
            {
                if (state.Result?.State == "succeeded") { Finish(); return; }
                if (state.PendingHandReleased && state.Owner.PendingTaskBuildLayers(cell.X,cell.Y)==0)
                {
                    Finish(CompanionNativeContact.Loaded(cell.X,cell.Y) && !Main.tile[cell.X,cell.Y].active() ?
                        null : "临时垫脚的拆除结果未确认。");
                    return;
                }
                if (state.Result != null || Main.GameUpdateCount-exit.Started > 600)
                    Finish("临时垫脚的拆除结果未确认。");
                return;
            }
            if (exit.Confirmed && !SameTemporaryStep(exit)) exit.Invalid = true;
            if (Main.GameUpdateCount-exit.Started > 600)
            {
                Finish(exit.Offered ? "未能站稳撤离，临时垫脚未拆。" : "未能返回工地出口。");
                return;
            }
            var travel = actor.TaskTravel;
            if (travel?.Arrived != true || travel.Temporary || !StableTaskArrival(travel) ||
                actor.Mobility.PreviousSelection >= 0 || !FreeHand(actor.Body)) return;
            if (!exit.Offered) { Finish(); return; }
            exit.Recovering = true;
            exit.Started = Main.GameUpdateCount;
            bool Owned()
            {
                if (OrderOf(actor)?.Exit != exit || !exit.Recovering || !SameTemporaryStep(exit) ||
                    actor.Body.Bottom.Y > exit.Landing.Y+1 || !CompanionNativeContact.ObservedSupport(actor.Body)) return false;
                var bounds = new BlueprintProjectionBounds(cell.X,cell.Y,1,1);
                foreach (var body in Main.player)
                    if (body != null && body.active && !body.dead && UnderFoot(bounds,body,CompanionNativeContact.Feet(body)))
                        return false;
                return true;
            }
            if (!state.Owner.TryTemporaryRemoval(cell.X,cell.Y,Owned,out var target) ||
                RemovalSlot(actor,state.Owner,target,out bool reachable)<0 || !reachable ||
                !ActorTileReachReady(actor.Body))
            { Finish("临时垫脚无法安全拆除。"); return; }
            PlanRemoval(step,state,target);
            if (state.Work?.Hand == null) Finish("临时垫脚无法安全拆除。");
        }
    }
}
