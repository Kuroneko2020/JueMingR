using System;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // This is a navigation hint only. The hand still needs the actual
        // projectile identity, target and arrival surface on every strike.
        internal static bool IsConstructionHookTarget(Player body,int x,int y)
        {
            var actor=CompanionHooks.ConstructionHost?.Owned(body);
            return actor?.TaskWork?.Current?.State is BlueprintWork state &&
                state.Order?.Perch?.Travel!=null && state.Order.Perch.Travel==actor.TaskTravel &&
                !state.Order.Perch.Edge.HasValue && state.Work?.Removal?.Region!=null &&
                state.Work.Point.X==x && state.Work.Point.Y==y;
        }

        // A direct pull can reach the underside of a work tile without
        // reaching its upper surface. Keep the actual attachment while the
        // last few pixels of pull settle. No simulated hook or Jump release.
        internal static bool HoldConstructionHook(Player body,CompanionMobilityState native)
        {
            var actor=CompanionHooks.ConstructionHost?.Owned(body);
            if (!(actor?.TaskWork?.Current?.State is BlueprintWork state) ||
                state.Order?.Site.Red==null || actor.TaskWork.Paused || actor.DrainingActions ||
                native!=actor.Mobility || native.AwaitingEquipmentObservation ||
                !native.ReachedHookAnchor(body) || !native.OwnsAttachedHooks(body,out _) ||
                body.grapCount!=1 || body.gravDir!=1 || body.mount.Active ||
                body.CCed || body.stoned || body.wet || body.pulley || body.noItems) return false;
            var work=state.Work;
            if (work?.Removal?.Region==null || work.Operation!="mine" || work.Removal.Worker!=body ||
                work.Removal.Bounds.Width!=1 || work.Removal.Bounds.Height!=1 ||
                work.Point!=native.Hook.Center.ToTileCoordinates() ||
                !state.Order.Site.Current || !ConstructionPermitted(work)) return false;
            if (work.Anchor!=null) return CanMineOwnAnchor(actor,work);
            var trip=state.Order.Perch;
            if (trip?.Travel==null || trip.Travel!=actor.TaskTravel || trip.Edge.HasValue ||
                native.Hook.type!=trip.Hook || !native.SourceCurrent(body) ||
                Math.Abs(body.Center.Y-native.Hook.Center.Y)>body.height+8) return false;
            if (body.velocity.LengthSquared()>.01f || Math.Abs(body.velocity.X)>.01f) return true;
            if (!CanLandAfterRemoval(body,work.Removal.Bounds,(int)(body.Bottom.Y/16),null)) return false;
            work.Anchor=native.Hook;
            work.AnchorKey=native.HookKey;
            return true;
        }

        // Called again at the native hand boundary. Player.Update can clear
        // grappling[] before ItemCheck; the actor's live projectile lease
        // survives that scratch reset. A later shot cannot inherit the hand.
        private static bool CanMineOwnAnchor(Actor actor,WorldUse work)
        {
            var body=actor.Body;
            var native=actor.Mobility;
            return work.Anchor!=null && work.Anchor==native.Hook && work.AnchorKey==native.HookKey &&
                native.ReachedHookAnchor(body) && native.Hook.Center.ToTileCoordinates()==work.Point &&
                native.SourceCurrent(body) && !native.AwaitingEquipmentObservation &&
                (body.grapCount==0 || body.grapCount==1 && native.OwnsAttachedHooks(body,out _) &&
                    Main.projectile[body.grappling[0]]==work.Anchor) &&
                body.active && !body.dead && !body.stoned && !body.mount.Active &&
                !body.CCed && !body.noItems && !body.wet && !body.pulley &&
                body.gravDir==1 && body.velocity.LengthSquared()<=.01f &&
                !CompanionZoneMotion.AtFeet(body,body.Bottom) &&
                CanLandAfterRemoval(body,work.Removal.Bounds,(int)(body.Bottom.Y/16),null);
        }
    }
}
