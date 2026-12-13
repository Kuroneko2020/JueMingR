using System;
using JueMingR.Features.Combat;
using JueMingR.Platform.Combat;
using JueMingR.TerrariaHost.Npcs;
using Terraria;

namespace JueMingR.TerrariaHost.Combat
{
    internal struct CombatDisplayRoute
    {
        internal NpcTrajectory Path;
        internal int Last;
        internal float Confidence;
        internal bool Boss;

        // A path may carry a much longer action horizon than the evidence
        // warrants drawing. Limits are absolute indices from the sample,
        // never a fresh allowance counted forward from the current frame.
        internal static int LastStep(NpcTrajectory path)
        {
            int last=path.Count-1;
            if(path.Quality==PredictionQuality.LimitedObservation)return Math.Min(last,12);
            if(path.Quality==PredictionQuality.ObservedTrend)return Math.Min(last,24);
            return last;
        }
        internal static float Strength(NpcTrajectory path)
        {
            if(path.Quality==PredictionQuality.LimitedObservation)return .35f;
            if(path.Quality==PredictionQuality.ObservedTrend)return .55f;
            return (path.Assumptions&(PredictionAssumption.ApproximateMechanism|PredictionAssumption.RandomRepresentative))==0?1f:.72f;
        }
        internal static CombatDisplayRoute Single(NpcTrajectory path,bool boss)
        {
            return new CombatDisplayRoute{Path=path,Last=LastStep(path),Confidence=Strength(path),Boss=boss};
        }
    }

    // Completed-world presentation owns these leases. No result enters the
    // action cache. For an ordinary single target we can directly consume
    // the selected Source, avoiding a second pass over the same motion.
    internal sealed class CombatDisplayRoutes
    {
        private const int Capacity=NpcPredictionCache.Capacity;
        private struct Entry
        {
            internal NpcIdentity Identity;
            internal int Links,Revision;
            internal long NearAttempt,FarAttempt,ValidTick;
            internal NpcDisplayForecast Forecast;
        }
        private readonly CombatBossRoster bosses=new CombatBossRoster();
        private readonly Entry[] leases=new Entry[Capacity];
        private readonly int[] slots=new int[Capacity];
        private readonly CombatDisplayRoute[] published=new CombatDisplayRoute[Capacity];
        private NpcDisplayPredictor predictor;
        private int cursor,requested;
        private long lastRound=-1;
        private bool active;
        internal int Count {get;private set;}
        internal bool Shared {get;private set;}
        internal int Requested {get{return requested;}}
        internal bool Active {get{return active;}}
        // A packet or SetDefaults can arrive after Prepare with the exact
        // same token and generation. Revoke just this publication, keeping
        // the other routes and the selection owner independent.
        internal bool Published(NpcTrajectory path)
        {
            var e=leases[path.Identity.Slot];
            return e.Revision==Revision && e.ValidTick==Tick && ReferenceEquals(e.Forecast?.Path,path) && e.Forecast.WindCurrent;
        }
        internal void InvalidateNpc(int slot,bool discontinuity)
        {
            if(!active || slot<0 || slot>=Capacity)return;
            leases[slot]=default(Entry);
            if(!Shared)for(int i=0;i<requested;i++)
            {
                int owner=slots[i];
                if(leases[owner].Forecast?.DependsOn(slot)==true)leases[owner]=default(Entry);
            }
            predictor?.ObserveNpcQueryUpdate(slot,discontinuity);
        }
        internal void InvalidatePlayer(Player player)
        {
            if(!active)return;
            predictor?.ObservePlayerRelocation(player);
            if(Shared)return;
            for(int i=0;i<requested;i++)
            {
                int slot=slots[i];
                var path=leases[slot].Forecast?.Path;
                if(path!=null && path.PlayerCondition.Kind!=PredictionPlayerConditionKind.None &&
                    ReferenceEquals(path.PlayerCondition.Sample.PlayerToken,player))leases[slot]=default(Entry);
            }
        }
        internal int Revision {get;private set;}
        internal long Tick {get;private set;}
        internal CombatDisplayRoute Read(int index){return published[index];}
#if DEBUG
        internal int NearAttempts {get;private set;}
        internal int FarAttempts {get;private set;}
        internal int Collections {get;private set;}
#endif
        internal void Clear()
        {
            if(!active)return;
            active=Shared=false;
            bosses.Clear();
            // Resetting terrain alone can retain the previous world tile array.
            predictor=null;
            Array.Clear(leases,0,Capacity);
            Array.Clear(published,0,Count);
            Tick=lastRound=-1;cursor=requested=Count=0;Revision++;
        }
        internal void Collect(NativeNpcObservation npcs,CombatSelection selection,long session)
        {
#if DEBUG
            Collections++;
#endif
            active=true;
            Tick=-1;Revision++;
            Array.Clear(published,0,Count);Count=requested=0;
            bosses.Collect(npcs,selection,session);
        }
        internal bool CanShareSelected(CombatSelection selection)
        {
            if(!selection.HasTarget)return false;
            // The last Twin still needs its own predicted attack clocks.
            int type=Main.npc[selection.Target.Slot].type;
            if(type==125 || type==126 || WormChains.Family(type)!=0)return false;
            return bosses.Count==0 || bosses.Count==1 && !bosses.HasExtra && bosses.Targets[0].whoAmI==selection.Target.Slot;
        }
        private NPC Extra(HostCombatObservation host,long tick,HostAttackAim attack)
        {
            var selection=host.Selection;
            if(selection.HasTarget && (bosses.Count==0 || !bosses.Excluded[selection.Target.Slot]))return Main.npc[selection.Target.Slot];
            if(bosses.Count!=0 && !bosses.HasExtra)return null;
            if(attack!=null && host.Options.ClearLine)
            {
                using(CombatPredictionWork.Optional(2))
                try
                {
                    var ranked=attack.DisplayCandidate(tick,bosses.Excluded);
                    if(ranked!=null)return ranked;
                }
                catch(CombatPredictionBudgetExceededException){ }
            }
            for(int i=0;i<selection.DisplayCount;i++)
            {
                var candidate=selection.DisplayCandidate(i);
                if(!bosses.Excluded[candidate.whoAmI])return candidate;
            }
            return null;
        }
        private void Request(NPC npc,CombatSelection selection,long session,long tick)
        {
            int slot=npc.whoAmI;
            var identity=CombatSelection.Identity(npc,session);
            int links=WormChains.IsHead(npc.type)?selection.Worms.Version(npc):0;
            ref var e=ref leases[slot];
            if(e.Revision!=Revision-1 || !e.Identity.Equals(identity) || e.Links!=links)
                e=new Entry{Identity=identity,Links=links,NearAttempt=-1,FarAttempt=-1,ValidTick=-1};
            e.Revision=Revision;
            slots[requested++]=slot;
            // Reentry (including sync within a GUC) rechecks dependencies.
            // Missing a refresh never grants another tick to stale points.
            e.ValidTick=-1;
            if(e.Forecast==null)return;
            try
            {
                if(e.Forecast.Current(tick))e.ValidTick=tick;
                else e.Forecast=null;
            }
            catch(CombatPredictionBudgetExceededException){ }
            catch(Exception error)
            {
                if(error is OutOfMemoryException || error is AccessViolationException)throw;
                e.Forecast=null;Prediction.AimLightTrace.Fault("route-validation",error,tick);
            }
        }
        private void Advance(int slot,long tick,bool far)
        {
            ref var e=ref leases[slot];
            var prior=e.Forecast;
            int remaining=e.ValidTick==tick?(int)(prior.Path.SampleTick+prior.VisibleSteps-tick):0;
            if(!far)
            {
                if(remaining>0 || e.NearAttempt==tick)return;
                e.NearAttempt=tick;
#if DEBUG
                NearAttempts++;
#endif
            }
            else
            {
                if(e.FarAttempt==tick)return;
                // Refill stable tails before their validity horizon. A stopped
                // short route is not extended every update just because it is short.
                if(remaining>0 && e.FarAttempt>=prior.Path.SampleTick &&
                    tick-prior.Path.SampleTick<HostCombatObservation.DisplayMaximumAge &&
                    (prior.Path.Quality==PredictionQuality.LimitedObservation || prior.Path.Quality==PredictionQuality.ObservedTrend))return;
                if(remaining>12 && tick-prior.Path.SampleTick<HostCombatObservation.DisplayMaximumAge &&
                    (remaining>=60 || e.FarAttempt>prior.Path.SampleTick))return;
                e.FarAttempt=tick;
#if DEBUG
                FarAttempts++;
#endif
            }
            try
            {
                // A long ordinary simulation can consume the whole allowance
                // without publishing. Reach an intermediate, modeled span
                // before competing for the full far tail on the next turn.
                int horizon=remaining<=12?48:NpcPredictionCache.Horizon;
                var next=far?predictor.Predict(e.Identity,tick,horizon):predictor.Near(e.Identity,tick);
                if(next==null || !next.Path.Identity.Equals(e.Identity) || next.Path.SampleTick!=tick ||
                    next.VisibleSteps<=0 || next.VisibleSteps<remaining && (next.Path.BudgetPaused || next.Path.Stop==PredictionStop.None && next.Confidence<prior.Confidence) || !next.Current(tick))return;
                e.Forecast=next;e.ValidTick=tick;
            }
            catch(CombatPredictionBudgetExceededException){ }
            catch(Exception error)
            {
                if(error is OutOfMemoryException || error is AccessViolationException)throw;
                Prediction.AimLightTrace.Fault("route-predict",error,tick);
            }
        }
        internal void Publish(HostCombatObservation host,long tick,HostAttackAim attack)
        {
            var selection=host.Selection;
            Tick=tick;
            Shared=CanShareSelected(selection);
            if(Shared)
            {
                var path=host.DisplayPath;
                requested=1;
                if(path!=null)published[Count++]=CombatDisplayRoute.Single(path,bosses.Count!=0);
                return;
            }
            using(CombatPredictionWork.Optional(3))
            {
                for(int i=0;i<bosses.Count;i++)Request(bosses.Targets[i],selection,host.Session,tick);
                var extra=Extra(host,tick,attack);
                if(extra!=null && WormChains.Family(extra.type)!=0 && !WormChains.IsHead(extra.type))extra=selection.Worms.Head(extra);
                if(extra!=null && !bosses.Excluded[extra.whoAmI])Request(extra,selection,host.Session,tick);
                if(requested==0)return;
                if(predictor==null)predictor=new NpcDisplayPredictor();
                if(lastRound!=tick)
                {
                    lastRound=tick;
                    // Two sweeps share the same cumulative owner. A slow tail
                    // cannot take a second turn before every missing prefix.
                    int start=cursor%requested;
                    cursor=(start+1)%requested;
                    for(int pass=0;pass<2;pass++)
                    for(int i=0;i<requested && CombatPredictionWork.TryContinue();i++)
                        Advance(slots[(start+i)%requested],tick,pass!=0);
                }
                for(int i=0;i<requested;i++)
                {
                    var entry=leases[slots[i]];
                    if(entry.ValidTick!=tick)continue;
                    var f=entry.Forecast;
                    published[Count++]=new CombatDisplayRoute{Path=f.Path,Last=Math.Min(f.Path.Count-1,f.VisibleSteps),Confidence=f.Confidence,Boss=i<bosses.Count};
                }
            }
        }
    }
}
