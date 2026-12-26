using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        private uint nextConstruction;
        private int stepSequence, stepSide, stepFloor;
        private Point stepTile;
        private Vector2 stepGoal;
        internal bool ReturningFromSite, TemporaryStepSpent;

        private bool FollowStep(Player body, CompanionMobilityState native, Vector2 goal, ref CompanionMobilityFrame frame)
        {
            if (stepSequence == 0) return false;
            if (native.Sequence != stepSequence || native.Action != CompanionMovementActivation.PlaceStep ||
                Vector2.DistanceSquared(goal, stepGoal) > GoalShift * GoalShift || native.Result == CompanionMobilityResult.Rejected ||
                native.Result == CompanionMobilityResult.Deferred || Main.GameUpdateCount - native.Started > 120 ||
                TemporaryControl || leavingZone || body.mount.Active || body.gravDir != 1 || body.wet || body.pulley ||
                body.grappling[0] >= 0 || CompanionZones.Current.ForbidBuild)
            { stepSequence = 0; return false; }

            // A client sees its prediction before the primary world stream.
            // Do not steer onto a predicted foothold while waiting for the echo.
            if (native.Result == CompanionMobilityResult.Started) return true;
            var point = native.Target.ToTileCoordinates();
            if (native.Result != CompanionMobilityResult.Completed || native.ConstructionTile == TileID.Rope ||
                supported && body.Bottom.Y <= point.Y * 16 + 1 ||
                !CompanionNativeContact.Loaded(point.X, point.Y) || !Main.tile[point.X,point.Y].nactive() ||
                Main.tile[point.X,point.Y].type != native.ConstructionTile || body.Bottom.Y > stepFloor * 16 + 1)
            { stepSequence = 0; return false; }

            // A solid ledge cannot be jumped through like a platform. Clear
            // the projecting edge with the actual body, then steer back into
            // the wall as the head passes the lip. No velocity edits.
            float outside = (native.Target.X - body.Center.X) * stepSide - 8 - body.width * .5f;
            bool back = supported && native.ConstructionTile != TileID.Platforms &&
                outside < Math.Max(1, body.velocity.X * stepSide + 1);
            frame.Move = back ? -stepSide : stepSide;
            frame.Jump = !back && (supported ? body.releaseJump : body.jump > 0);
            frame.ActionId = pendingAction = ++actionId;
            GuardBoundary(body, ref frame);
            return true;
        }

        internal int ConstructionCells { get; private set; }

        internal bool AirWork { private get; set; }
        internal bool BoardForWork { private get; set; }

        // Reuse the navigator's native capability comparison. Equipping a
        // hook or changing mount options must reopen a failed approach.
        internal (int Mode,CompanionMountChoice[] Mounts) ConstructionMode => (capability,observedMounts);

        // A finite source can launch a hand in a clear column. It can
        // never substitute for a permanent hover when holding or exiting.
        internal static CompanionMountChoice WorkMount(Player body,CompanionMobilitySnapshot state,float rise=0)
        {
            if (body.mount.Active || state.MountChoices == null || body.noItems || body.cursed) return default;
            CompanionMountChoice finite=default;
            foreach (var choice in state.MountChoices)
            {
                if (choice.Type == MountID.Drill || MountID.Sets.DontHoldItems[choice.Type] ||
                    choice.Type == MountID.Bat && body.dripping || !choice.SourceCurrent(body) ||
                    !CompanionMobilityGeometry.MountFits(body,choice.Type)) continue;
                bool unlimited=choice.Hover && choice.FlightTicks==CompanionMountChoice.UnboundedFlight;
                if (!unlimited)
                {
                    if (rise<=0 || !choice.CanFly || finite.Valid || !CompanionNativeContact.ObservedSupport(body)) continue;
                    var data=CompanionMobilityState.MountData(choice.Type);
                    if (data==null || !CanCoverRise(rise,data.jumpHeight,data.jumpSpeed,
                        CompanionMobilityState.FlightBudget(body,choice.Type,data))) continue;
                }
                using (CompanionCollisionScope.Save()) if (!body.mount.CanMount(choice.Type,body)) continue;
                if (unlimited) return choice;
                finite=choice;
            }
            return finite;
        }

        // Admit a transit through hand range. This never certifies a safe
        // stand or escape. Fuel, contacts and extra jumps are read again
        // during the climb, including after an equipment change.
        internal static bool WorkLift(Player body,CompanionMobilityState native,float rise)
        {
            var state=native.Observed;
            if (body.mount.Active)
                return !MountID.Sets.DontHoldItems[body.mount.Type] && (state.UnlimitedMountHover ||
                    state.MountFly && (state.MountFlightTime>0 || body.jump>0) &&
                    (state.MountFatigueMax<=0 || state.MountFatigue<state.MountFatigueMax));
            if (rise<=CompanionRouteGrid.JumpRise(state) || body.jump>0 ||
                CanFly(body,native) && WingLiftRows(state,state.WingTime,CompanionNativeContact.ObservedSupport(body))*16>=rise)
                return true;
            // A dry, open column supplies neither a hook anchor nor a
            // climbable wall. Those paths belong to ordinary navigation.
            state.HookRange=0;
            state.WallGrip=0;
            return (state.ExtraJumps!=0 || state.RocketAvailable) && ReachableHeight(state,rise);
        }

        // A work approach is a clear horizontal leg followed by a short
        // rise. The hand may interrupt a jump as soon as it is usable,
        // but a rider can finish approaching a productive hover point.
        private bool ApproachAirWork(Player body,CompanionMobilityState native,Vector2 goal,ref CompanionMobilityFrame frame)
        {
            var state = native.Observed;
            if (!state.Ready || native.AwaitingEquipmentObservation || state.Controlled || state.Wet ||
                state.Pulley || state.GrappleAttached || state.GrappleInFlight || body.gravDir != 1) return false;
            var delta = goal-body.Bottom;
            var mount = BoardForWork || delta.Y>0 || -delta.Y>CompanionRouteGrid.JumpRise(state)
                ? WorkMount(body,state,BoardForWork ? 0 : -delta.Y) : default;
            if (mount.Valid)
            {
                if (state.HandBusy || native.Result == CompanionMobilityResult.Started) return true;
                frame.Activation = CompanionMovementActivation.QuickMount;
                frame.MountTypePlusOne = mount.Type+1;
                frame.ItemSlot = mount.ItemSlot;
                frame.Sequence = transportSequence = ++sequence;
                frame.ActionId = pendingAction = ++actionId;
                return true;
            }
            // This short leg owns only a proven direct rise or hover.
            // Equipment may change during the trip. Fall through to ordinary
            // navigation for ground, wall, hook and finite-flight approaches.
            if (BoardForWork || !state.UnlimitedMountHover && (delta.Y>0 || !WorkLift(body,native,-delta.Y))) return false;
            if (body.mount.Active && !state.UnlimitedMountHover)
            {
                if (!Ride(body,state,delta,Vector2.Zero,false,ref frame)) return false;
                GuardBoundary(body,ref frame);
                return true;
            }
            var drift = CompanionStepSelector.RestDrift(body.velocity.X,body.runSlowdown);
            if (Math.Abs(delta.X-drift)>1) frame.Move=Math.Sign(delta.X-drift);
            if (Math.Abs(delta.X)<=6)
            {
                if (body.mount.Active && state.UnlimitedMountHover)
                {
                    frame.Vertical = HoverPursuit(body,delta.Y,0);
                    // Follow spacing can leave a stationary rider several
                    // pixels inside the target. Until the hand accepts the
                    // actual body, finish the last few pixels of this leg.
                    if (frame.Vertical==0 && Math.Abs(body.velocity.Y)<.01f && Math.Abs(delta.Y)>1)
                        frame.Vertical=Math.Sign(delta.Y);
                    if (supported && frame.Vertical<0 && !body.releaseUp) frame.Jump=state.ReleaseJump;
                }
                else if (delta.Y < -1)
                {
                    frame.Jump = supported ? state.ReleaseJump : body.jump>0 ||
                        CanFly(body,native) && state.WingTime>0 || ContinueAscent(body,state);
                }
            }
            frame.ActionId = pendingAction = ++actionId;
            GuardBoundary(body,ref frame);
            return true;
        }

        // Clearance planning can use already available lift. Boarding a
        // different mount and reaching the stand remain navigation actions.
        internal static int ConstructionRise(Player body,CompanionMobilityState native)
        {
            var state = native.Observed;
            int jump = (int)(CompanionRouteGrid.JumpRise(state)/16);
            if (!state.Ready || native.AwaitingEquipmentObservation || state.Controlled || state.Wet ||
                state.Pulley || state.GrappleAttached || state.GrappleInFlight) return 0;
            if (body.mount.Active && state.UnlimitedMountHover) return ExitRows;
            return CanFly(body,native) ? Math.Max(jump,WingLiftRows(state,state.WingTime,grounded:true)) : jump;
        }

        // A known bank outside the work area can replace an old foothold
        // only with a usable lift and both legs clear for that actual shape.
        // Never infer fuel from a later landing or treat unknown space as air.
        internal bool DirectBankFlight(Player body, CompanionMobilityState native, Vector2 bank)
        {
            var state = native.Observed;
            var delta = bank - body.Bottom;
            if (!state.Ready || native.AwaitingEquipmentObservation || body.gravDir != 1 || state.Wet ||
                state.Controlled || state.Pulley || state.GrappleAttached || state.GrappleInFlight ||
                delta.Y > 0 || -delta.Y > ExitRows * 16 || Math.Abs(delta.X) > ExitRows * 16 ||
                !FootingAfterDismount(body,bank)) return false;
            bool Clear(int width, int height)
            {
                var turn = new Vector2(body.Bottom.X - width * .5f, bank.Y - height);
                return CompanionMobilityGeometry.TransportSpace(turn,width,height + (int)Math.Ceiling(-delta.Y)) &&
                    CompanionMobilityGeometry.TransportSpace(turn + new Vector2(Math.Min(0,delta.X),0),
                        width + (int)Math.Ceiling(Math.Abs(delta.X)),height);
            }
            if (CanFly(body,native) && state.WingTime > 0 &&
                WingLiftRows(state,state.WingTime,grounded:true) * 16 >= -delta.Y && Clear(body.width,body.height))
                return true;
            if (body.mount.Active) return state.UnlimitedMountHover && Clear(body.width,body.height);
            if (state.MountChoices == null || body.noItems || body.cursed) return false;
            foreach (var choice in state.MountChoices)
            {
                if (!choice.Hover || choice.FlightTicks != CompanionMountChoice.UnboundedFlight ||
                    choice.Type == MountID.Drill || choice.Type == MountID.Bat && body.dripping ||
                    !choice.SourceCurrent(body) || !CompanionMobilityGeometry.MountFits(body,choice.Type) ||
                    !Clear(choice.Width,choice.Height)) continue;
                using (CompanionCollisionScope.Save()) if (body.mount.CanMount(choice.Type,body)) return true;
            }
            return false;
        }

        // Ordinary follow and a red order's final retreat can share the
        // local cliff proof. The latter must leave a recoverable foothold,
        // never a rope, and cannot repeat after spending it.
        private bool TryConstruction(Player body, CompanionMobilityState native, Vector2 goal, ref CompanionMobilityFrame frame)
        {
            ConstructionCells = 0;
            var state = native.Observed;
            uint now = Main.GameUpdateCount;
            if (CompanionZones.Current.ForbidBuild || ReturningFromSite && (TemporaryStepSpent || state.StepSlotPlusOne == 0) ||
                state.StepSlotPlusOne == 0 && state.RopeSlotPlusOne == 0 ||
                committed || !supported || Flying || leavingZone || TemporaryControl ||
                ownerAirFrames != 0 || body.mount.Active || state.Pulley || state.Wet || state.HandBusy || state.DashActive ||
                body.gravDir != 1f || body.noItems || body.cursed || body.Size != body.DefaultSize ||
                state.GrappleAttached || state.GrappleInFlight || native.AwaitingEquipmentObservation ||
                native.Result == CompanionMobilityResult.Started ||
                QueryStatus != NavigationQueryStatus.NoRouteInKnownGraph &&
                !(QueryStatus == NavigationQueryStatus.NeedsMoreRegion && now - lastRouteRequest >= RouteAbandonFrames) ||
                Vector2.DistanceSquared(goal, requestGoal) > GoalShift * GoalShift ||
                now - lastRouteRequest < RouteCooldown || nextConstruction != 0 && unchecked((int)(now - nextConstruction)) < 0)
                return false;

            var feet = body.Bottom;
            int floor = (int)Math.Round(feet.Y / 16f), top = (int)Math.Round(goal.Y / 16f);
            int side = Math.Sign(goal.X - feet.X);
            int rise = floor - top;
            float jump = CompanionRouteGrid.JumpRise(state);
            // Vanilla can step up the last tile. Require clearance to land
            // on both halves, and never place for a reachable ordinary hop.
            // A grip leaves the feet up to four tiles below a single rope
            // link. Its native extra reach lets us aim above a solid step.
            bool CanReach(int firstRise) => Math.Max(firstRise, rise - firstRise) * 16 <= jump - 6;
            int ropeHeight = Math.Min(8, rise);
            bool foothold = state.StepSlotPlusOne != 0 && CanReach(rise / 2);
            bool canGrip = !ReturningFromSite && state.RopeSlotPlusOne != 0 && CanReach(ropeHeight - 4);
            if (side == 0 || rise * 16 <= jump + 16 || rise > 12 || !foothold && !canGrip ||
                Math.Abs(feet.Y - floor * 16) > 1f || Math.Abs(goal.Y - top * 16) > 2f ||
                Math.Abs(feet.X - goal.X) > 32 * 16 || CompanionZoneMotion.AtFeet(body, goal)) return false;
            nextConstruction = now + 30;
            // A throttled mount search or a still-pending route is not
            // evidence for spending an item at an open, flyable bank.
            if (DirectBankFlight(body,native,goal)) return false;
            int reads = 0;
            for (int offset = 1; offset <= 5; offset++)
            {
                int bank = (int)(feet.X / 16f) + offset * side;
                if (!CompanionNativeContact.Loaded(bank, floor - 1)) break;
                reads++;
                if (!Main.tile[bank, floor - 1].active()) continue;
                int x = bank - side;
                bool rope = canGrip && state.StepSourceType != ItemID.WoodPlatform &&
                    !CompanionZones.Current.Has(x, floor - ropeHeight, ZoneKind.Interact);
                if (!rope && !foothold) break;
                if ((goal.X - bank * 16 - 8) * side < 0 || !SafeBank(body, x, floor, top, side, ref reads)) break;
                ConstructionCells = reads;
                ClearProgram();
                frame.Activation = CompanionMovementActivation.PlaceStep;
                frame.ItemSlot = (rope ? state.RopeSlotPlusOne : state.StepSlotPlusOne) - 1;
                frame.Sequence = stepSequence = ++sequence;
                stepFloor = floor;
                stepTile = new Point(x, floor - (rope ? ropeHeight : rise / 2));
                stepGoal = goal;
                stepSide = side;
                frame.WorldX = x * 16 + 8;
                frame.WorldY = stepTile.Y * 16 + 8;
                frame.Status = "寻找落脚点";
                return true;
            }
            ConstructionCells = reads;
            return false;
        }

        // No destruction, attachment to houses or modification of wiring.
        // Check the whole approach and both landings, not just the empty aim.
        // A previous step (including a rope) also closes this candidate.
        private bool SafeBank(Player body, int x, int floor, int top, int side, ref int reads)
        {
            var zones = CompanionZones.Current;
            if (!zones.Ready || zones.ForbidBuild || floor - top < 6 || floor - top > 12 ||
                Math.Abs(body.Bottom.Y - floor * 16) > 1f || (x * 16 + 8 - body.Center.X) * side < -4 ||
                Math.Abs(x * 16 + 8 - body.Center.X) > 4 * 16 ||
                zones.Intersects(x - 5, top - 4, x + 5, floor, ZoneKind.Move) ||
                zones.Intersects(x - 1, top, x + 1, floor - 3, ZoneKind.Build)) return false;
            int approach = Math.Max(3, (int)Math.Ceiling(Math.Abs(body.Center.X - (x * 16 + 8)) / 16f));
            for (int i = -5; i <= 5; i++)
                for (int y = top - 4; y <= floor + 1; y++)
                {
                    int column = x + i * side;
                    reads++;
                    if (!CompanionNativeContact.Loaded(column, y)) return false;
                    Tile tile = Main.tile[column, y];
                    // A sealed unsafe dirt backdrop can remain after red
                    // demolition. Never extend this exception to follow,
                    // housing walls, painted or coated backdrops.
                    if (tile.wall != 0 && (!ReturningFromSite ||
                        tile.wall != WallID.DirtUnsafe && (tile.wall < WallID.DirtUnsafe1 || tile.wall > WallID.DirtUnsafe4) ||
                        tile.wallColor() != 0 || tile.invisibleWall() || tile.fullbrightWall()) ||
                        tile.liquid != 0 || tile.wire() || tile.wire2() || tile.wire3() || tile.wire4() ||
                        tile.actuator() || tile.inActive() || tile.color() != 0 || tile.invisibleBlock() ||
                        tile.fullbrightBlock() || tile.halfBrick() || tile.slope() != 0) return false;
                    if (tile.active() && tile.type != TileID.Dirt && tile.type != TileID.Stone && tile.type != TileID.ClayBlock &&
                        tile.type != TileID.Mud && tile.type != TileID.Grass && tile.type != TileID.JungleGrass &&
                        tile.type != TileID.SnowBlock && tile.type != TileID.IceBlock) return false;
                    // Protect only the actual take-off lane, the face carrying
                    // the step and two tiles of landing. Natural hollows in
                    // the bank and changes in height farther away are fine.
                    if (i <= 0 && i >= -approach &&
                        y <= floor && tile.active() != (y == floor)) return false;
                    if (i > 0 && i <= 2 && (y <= top + 1 || i == 1) && y < floor &&
                        tile.active() != (y >= top)) return false;
                }
            return true;
        }

        internal bool StepSiteCurrent(Player body, Point cell, bool rope)
        {
            int reads = 0;
            int floor = stepFloor;
            int side = Math.Sign(lastGoal.X - body.Center.X);
            int top = (int)Math.Round(lastGoal.Y / 16f);
            bool ready = hasGoal && side == stepSide && cell == stepTile && !leavingZone && !TemporaryControl &&
                (!rope || !CompanionZones.Current.Has(cell.X, cell.Y, ZoneKind.Interact)) &&
                SafeBank(body, cell.X, floor, top, side, ref reads);
            ConstructionCells += reads;
            return ready;
        }
    }
}
