using System;
using JueMingR.Features.Movement;
using JueMingR.TerrariaHost.Movement;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class CompanionNavigator
    {
        // Only the current ascent can own inputs. Its last departure survives a
        // switch from work to Follow so a safe return to the same floor does
        // not qualify the same failed shot again. ResetPosition drops both.
        private struct Overhead
        {
            internal bool Active, Failed;
            internal Vector2 Anchor, Origin;
            internal int Type, Side, Release, Terrain;
            internal uint Started, Issued;
            internal float LaunchX, ReleaseY;
        }

        private Overhead overhead;
        private int overheadShot;
        // Construction may protect this one tile while the approach is
        // actually running, even before the projectile exists.
        internal Point? ReservedHook => overhead.Active && Main.GameUpdateCount - overhead.Issued <= 1
            ? overhead.Anchor.ToTileCoordinates() : (Point?)null;
        internal int OverheadSteps { get; private set; }
        private const int OverheadBudget = 512;

        // Player.GetGrapplingForces, ordinary centre-seeking hooks only.
        // This estimate ranks launch positions. Only the live vanilla call
        // below can supply the impulse for the actual Jump+Down release.
        private static float PullSpeed(int type)
        {
            switch (type)
            {
                case 315: return 14f;
                case 73: case 74: return 12.5f;
                case 487: return 12f;
                case 646: case 647: case 648: case 649: return 16f;
                default: return 11f;
            }
        }

        private static int LipTerrain(Point tile)
        {
            int key = 0;
            // A 20 px body passing beside the anchor needs both adjacent
            // columns. Opening the outer one can make the same shot viable.
            for (int side = -2; side <= 2; side++)
                for (int row = tile.Y - 1; row <= tile.Y + 1; row++)
                {
                    int x=tile.X+side;
                    int kind=CompanionRouteGrid.Classify(x,row);
                    if (kind==CompanionRouteGrid.Solid || kind==CompanionRouteGrid.Platform)
                    {
                        var cell=Main.tile[x,row];
                        kind+=4*(cell.slope()+(cell.halfBrick() ? 8 : 0));
                    }
                    key=unchecked(key*67+kind);
                }
            return key;
        }

        // The actor and its support can be wider than the hook. If the
        // vertical pull would clip a diagonal, try one takeoff on either
        // side. A real sweep and a supported walk still have to fit.
        private bool PlanHangingPull(Player body,in CompanionMobilitySnapshot state)
        {
            if (CompanionMobilityGeometry.HookAnchor(body,overhead.Anchor,state.HookType,state.HookRange,true))
                return true;
            float height=body.Center.Y-overhead.Anchor.Y;
            float offset=height*Math.Max(4,body.width*.5f-6)/(8+body.height*.5f);
            for (int i=0;i<3;i++)
            {
                var start=new Vector2(overhead.Anchor.X+(i==0 ? 0 : i==1 ? offset : -offset),body.Center.Y);
                float walk=start.X-body.Center.X;
                if (Math.Abs(walk)<1 || !DirectApproach(body,walk,32) ||
                    !ExitStrip(body,body.position,body.position+new Vector2(walk,0),true) ||
                    !CompanionMobilityGeometry.HookAnchorAt(body,start,overhead.Anchor,state.HookType,state.HookRange,true))
                    continue;
                overhead.LaunchX=start.X;
                return true;
            }
            return false;
        }

        // A sidestep to the launch point can span several grounded frames.
        // Re-evaluate the same lift on each one: merely wearing short wings
        // cannot take the approach back from the hook on the next frame.
        private static bool WingsCoverRise(in CompanionMobilitySnapshot state, float rise) =>
            state.UnlimitedWings || state.WingTime > 0 && WingLiftRows(state,state.WingTime,grounded:true)*16 >= rise;

        private bool TryOverheadHook(Player body, CompanionMobilityState native, float dx, float rise,
            bool wings, ref CompanionMobilityFrame frame)
        {
            var state = native.Observed;
            if (!supported || committed || state.HookRange <= 0f || body.mount.Active || state.Wet ||
                state.Pulley || body.gravDir != 1 || state.GrappleAttached || state.GrappleInFlight ||
                body.noItems || body.cursed || HookPull.At == null ||
                native.AwaitingEquipmentObservation || state.DashActive || state.RunSlowdown <= 0f ||
                route != null || routeMissing.HasValue || missingContact.HasValue || native.Result == CompanionMobilityResult.Started ||
                Math.Abs(body.velocity.X) > .1f || Math.Abs(dx) > GoalShift ||
                rise < LiftHeight || rise < CompanionRouteGrid.JumpRise(state) ||
                rise > state.HookRange + body.height || CompanionZoneMotion.AtFeet(body, lastGoal)) return false;
            if (wings && WingsCoverRise(state,rise)) return false;

            // A real landing can straddle an edge with its centre over air.
            // Try the centre first, then only tiles overlapping the same
            // footprint as the reserved landing. Keep the navigation goal.
            int middle = (int)(lastGoal.X / 16f), y = (int)Math.Round(lastGoal.Y / 16f);
            for (int probe=0;probe<6;probe++)
            {
                int x = middle + (probe%3 == 0 ? 0 : probe%3 == 1 ? -1 : 1);
                int row = y + probe/3;
                if (x*16 >= lastGoal.X+body.width*.5f || (x+1)*16 <= lastGoal.X-body.width*.5f) continue;
                AgilityCells++;
                if (!CompanionMobilityGeometry.Known(x, row)) return false;
                var tile = Main.tile[x, row];
                if (!tile.nactive() || !Main.tileSolid[tile.type]) continue;
                // Navigation aims at the usable upper surface, but the
                // worker has identified its lower face as the first hit.
                if (probe<3 && HostCompanions.IsConstructionHookTarget(body,x,row+1)) continue;
                // Vanilla can attach to a platform. Only the exact work
                // tile may use this direct pull: it is not a solid lip for
                // the turn-over forecast or an ordinary follow destination.
                bool platform=Main.tileSolidTop[tile.type];
                if (platform && (tile.type!=Terraria.ID.TileID.Platforms ||
                    !HostCompanions.IsConstructionHookTarget(body,x,row))) continue;
                var anchor = new Vector2(x * 16 + 8, row * 16 + 8);
                int terrain = LipTerrain(new Point(x, row));
                if (overhead.Failed && overhead.Type == state.HookType && overhead.Anchor == anchor && overhead.Terrain == terrain &&
                    Math.Abs(overhead.Origin.Y - body.Center.Y) < 16f &&
                    Math.Abs(overhead.Origin.X - body.Center.X) <= GoalShift) return false;

                overhead = new Overhead { Anchor = anchor, Origin = body.Center, Type = state.HookType,
                    Active = true, Started = Main.GameUpdateCount, Issued = Main.GameUpdateCount, Terrain = terrain };
                overheadShot = 0;
                if (!platform && CanClimbPlatform(body, state) && !tile.halfBrick() && tile.slope() == 0 && PlanOverhead(body, state))
                    return ContinueOverhead(body, native, Main.GameUpdateCount, false, ref frame);

                // A closed shaft still permits a direct pull to its lip,
                // e.g. to reach a moving owner. Do not commit to a shaft
                // whose only known return would cost life.
                overhead.Side = 0;
                overhead.LaunchX = body.Center.X;
                if (rise > (25 + body.extraFall) * 16f && !SmartFallCapabilities.FallImmune(body) ||
                    HostCompanions.IsConstructionHookTarget(body,x,row) && !PlanHangingPull(body,state))
                {
                    overhead.Active = false;
                    overhead.Failed = true;
                    return false;
                }
                return ContinueOverhead(body, native, Main.GameUpdateCount, false, ref frame);
            }
            return false;
        }

        // The narrow arc uses outward acceleration to brake the pull. A
        // slower hook can instead approach the corner on a wider diagonal
        // and slide up its side. Test both mirrors and only a few release
        // steps near the earliest possible apex, once per new departure.
        private bool PlanOverhead(Player body, in CompanionMobilitySnapshot state)
        {
            float h = body.Center.Y - overhead.Anchor.Y;
            float shoulder = 8f + body.width * .5f, head = 8f + body.height * .5f;
            if (h <= head || state.Gravity <= 0f) return false;
            int near = body.Center.X < overhead.Anchor.X ? -1 : 1;
            for (int i = 0; i < 4 && OverheadSteps < OverheadBudget; i++)
            {
                int side = (i & 1) == 0 ? near : -near;
                float offset = i < 2 ? h * shoulder / (head + body.height) : h * (shoulder + Deviation) / head;
                var start = new Vector2(overhead.Anchor.X + side * offset, body.Center.Y);
                float walk = start.X - body.Center.X;
                if (Math.Abs(walk) > 32 * 12 || !ExitStrip(body, body.position, body.position + new Vector2(walk, 0), true) ||
                    !DirectApproach(body, walk, 32) ||
                    !CompanionMobilityGeometry.HookAnchorAt(body, start, overhead.Anchor, state.HookType, state.HookRange, true))
                    continue;
                overhead.Side = side;
                var pull = Vector2.Normalize(overhead.Anchor - start) * PullSpeed(state.HookType);
                float coast = CompanionStepSelector.RestDrift(-pull.Y - .01f, state.Gravity);
                int first = Math.Max(1, (int)Math.Ceiling((h + head - coast) / -pull.Y) - 1);
                for (int n = first; n < first + 5 && OverheadSteps < OverheadBudget; n++)
                {
                    var center = start + n * pull;
                    if (center.Y + pull.Y < overhead.Anchor.Y + head) break;
                    if (!OverheadLanding(body, state, center, pull)) continue;
                    overhead.LaunchX = start.X;
                    overhead.ReleaseY = center.Y;
                    return true;
                }
            }
            return false;
        }

        private int EdgeMove(Player body, Vector2 position, Vector2 velocity)
        {
            if (position.Y >= overhead.Anchor.Y + 8 && velocity.Y < 0f) return overhead.Side;
            float drift = CompanionStepSelector.RestDrift(velocity.X, body.runSlowdown * .5f);
            float gap = overhead.Anchor.X - (position.X + body.width * .5f + drift);
            return Math.Abs(gap) < 1f ? 0 : Math.Sign(gap);
        }

        // Use exactly the same input rule for prediction and playback. The
        // release frame itself retains the hook impulse; normal air controls
        // start one Update later. A ceiling contact or the old floor cannot
        // complete this action. Release storage is shared with rescue; only
        // one of the two can own the live hook and the matching receipt.
        private bool OverheadLanding(Player body, in CompanionMobilitySnapshot state, Vector2 center, Vector2 pull)
        {
            pull.Y += .01f;
            Vector2 from = center - body.Size * .5f;
            if (pull.LengthSquared() > 256f || !CompanionNativeContact.TryMove(body, from, pull,
                new CompanionNativeContact.PlatformContact(true, false, true), false, out var first) ||
                first.Ground || Hazard(body, first.Position) || CompanionZoneMotion.Enters(body, from, first.Position)) return false;
            if (releasePath == null) releasePath = new Vector2[ReleaseHorizon];
            var shape = CompanionMotionBody.ForNavigator(body, state);
            shape.Grapple = -1;
            var pose = new CompanionMotionState { Position = first.Position, Velocity = first.Velocity, StairFall = first.StairFall };
            float deck = overhead.Anchor.Y - 8 - body.height, apex = from.Y;
            for (int i = 0; i < ReleaseHorizon && OverheadSteps < OverheadBudget; i++)
            {
                releasePath[i] = pose.Position;
                int move = EdgeMove(body, pose.Position, pose.Velocity);
                var input = new CompanionMotionInput(move < 0, move > 0, false, false, false);
                OverheadSteps++;
                if (!CompanionMotionForecast.Step(shape, input, ref pose, out _, out bool ground) ||
                    Hazard(body, pose.Position) || CompanionZoneMotion.Enters(body, releasePath[i], pose.Position)) return false;
                apex = Math.Min(apex, pose.Position.Y);
                if (pose.Velocity.Y >= 0f && pose.Position.Y > deck + 1f) return false;
                if (!ground) continue;
                float stop = pose.Position.X + body.width * .5f + CompanionStepSelector.RestDrift(pose.Velocity.X, body.runSlowdown);
                if (Math.Abs(pose.Position.Y - deck) > 1f || Math.Abs(stop - overhead.Anchor.X) >= body.width * .5f + 7 ||
                    !CompanionNativeContact.TryMove(body, pose.Position, Vector2.UnitY,
                        CompanionNativeContact.PlatformContact.Geometry(true), false, out var floor) || !floor.Ground ||
                    SmartFallDecision.Risk(pose.Position.Y, (int)(apex / 16f), 1f, body.extraFall, 0, 1f,
                        body.stoned, SmartFallCapabilities.FallImmune(body), false, 1f)) return false;
                releaseLength = i + 1;
                return true;
            }
            return false;
        }

        private bool ContinueOverhead(Player body, CompanionMobilityState native, uint now, bool interrupted,
            ref CompanionMobilityFrame frame)
        {
            var state = native.Observed;
            overhead.Active = false;
            Point tile = overhead.Anchor.ToTileCoordinates();
            if (interrupted || !equipmentTravel || leavingZone || state.Pulley || state.Wet || state.DashActive ||
                body.mount.Active || body.gravDir != 1 || native.AwaitingEquipmentObservation ||
                now - overhead.Issued > 1 || now - overhead.Started > ReplanWindow || Math.Abs(lastGoal.X - overhead.Anchor.X) > GoalShift ||
                Math.Abs(lastGoal.Y - overhead.Anchor.Y) > GoalShift || !CompanionMobilityGeometry.Known(tile.X, tile.Y) ||
                !Main.tile[tile.X, tile.Y].nactive()) return false;

            if (overhead.Release != 0)
            {
                // Keep an unsuccessful return across job changes. A real
                // landing above the departure retires the attempt instead.
                if (supported || native.Action != CompanionMovementActivation.ReleaseHook ||
                    native.Sequence != overhead.Release || native.Result != CompanionMobilityResult.Completed ||
                    releaseFrame >= releaseLength || Vector2.DistanceSquared(body.position, releasePath[releaseFrame]) > Deviation * Deviation)
                {
                    overhead.Failed = !supported || body.Center.Y > overhead.Origin.Y - 16f;
                    return false;
                }
                releaseFrame++;
                frame.Move = EdgeMove(body, body.position, body.velocity);
                GuardBoundary(body, ref frame);
            }
            else if (overheadShot == 0 || retryHookAt == now)
            {
                if (!supported || state.GrappleAttached || state.GrappleInFlight || state.HookType != overhead.Type ||
                    Math.Abs(body.Center.Y - overhead.Origin.Y) > 1f || body.noItems || body.cursed) return false;
                float gap = overhead.LaunchX - body.Center.X;
                float drift = CompanionStepSelector.RestDrift(body.velocity.X, state.RunSlowdown);
                // A sub-tile approach error can change a barely clear arc
                // into a head collision. Coast first, then trim the final
                // offset at walking speed before aiming from the real body.
                float tolerance = Math.Max(.25f, state.RunAcceleration * 2f);
                if (Math.Abs(gap) > tolerance || Math.Abs(body.velocity.X) > .01f)
                {
                    float brakeBand = Math.Max(tolerance, Math.Abs(body.velocity.X));
                    frame.Move = Math.Abs(gap - drift) > brakeBand ? Math.Sign(gap - drift) : 0;
                    float speed = body.velocity.X + frame.Move * state.RunAcceleration;
                    float brake = speed + CompanionStepSelector.RestDrift(speed, state.RunSlowdown);
                    if (!DirectApproach(body, brake) ||
                        !ExitStrip(body, body.position, body.position + new Vector2(brake, 0), true)) return false;
                    GuardBoundary(body, ref frame);
                }
                else
                {
                    // Host hand arbitration must see the request to release
                    // a held attack. A withheld edge is not a failed shot.
                    if (!CompanionMobilityGeometry.HookAnchor(body, overhead.Anchor,
                        state.HookType, state.HookRange, true)) return false;
                    frame.Activation = CompanionMovementActivation.Hook;
                    frame.Sequence = overheadShot = ++sequence;
                    frame.WorldX = overhead.Anchor.X;
                    frame.WorldY = overhead.Anchor.Y;
                }
            }
            else
            {
                if (native.Action != CompanionMovementActivation.Hook || native.Sequence != overheadShot ||
                    !native.LiveHook(body) || !native.SourceCurrent(body) || native.Result == CompanionMobilityResult.Rejected)
                    return false;
                if (!state.GrappleInFlight && native.Result != CompanionMobilityResult.Started)
                {
                    if (!native.ReachedHookAnchor(body) || native.Hook.Center.ToTileCoordinates() != tile ||
                        !native.OwnsAttachedHooks(body, out bool directional) || !body.releaseJump) return false;
                    HookPull.At(body, body.Center, out _, out float x, out float y);
                    if (overhead.Side == 0)
                    {
                        if (y >= 0f || body.Top.Y <= overhead.Anchor.Y + 8 - y)
                        {
                            overhead.Failed = true;
                            return false;
                        }
                    }
                    else if (body.Center.Y <= overhead.ReleaseY - y * .5f)
                    {
                        if (directional || !OverheadLanding(body, state, body.Center, new Vector2(x, y)))
                        {
                            overhead.Failed = true;
                            return false;
                        }
                        frame.Activation = CompanionMovementActivation.ReleaseHook;
                        frame.Sequence = overhead.Release = ++sequence;
                        frame.Drop = true;
                        releaseFrame = 0;
                    }
                }
            }
            Interrupt();
            hookControl = true;
            if (overheadShot == 0 || frame.Activation == CompanionMovementActivation.Hook)
                frame.ActionId = pendingAction = ++actionId;
            overhead.Issued = now;
            overhead.Active = !awaitingCell.HasValue;
            return true;
        }
    }
}
