using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        private static int defenseSourceCalls;
        private static void CountDefenseSource() => defenseSourceCalls++;

        // Reuse the encounter's isolated world and real scalar birth hook. Keep
        // collecting independent transitions when replaying the old missing source.
        private static void DefenseDemand(object context,object host,object input,object crew,Player owner,
            Guid first,Guid second,Type field,int slot,MethodInfo hook)
        {
            var failures=new List<string>();
            void Check(bool ok,string label) { if(!ok) failures.Add(label); }
            var counter=new Harmony("JueMingR.Tests.DefenseDemand");
            var record=AccessTools.Method(field,"RecordShotSource");
            var source=(Func<Projectile,NPC>)AccessTools.Method(field,"ShotEnemy").CreateDelegate(typeof(Func<Projectile,NPC>));
            var builds=AccessTools.Property(field,"SnapshotBuilds");
            long Snapshots()=>(long)builds.GetValue(null);
            var enemy=(NPC)AccessTools.Method(typeof(NPC),"NewNPCInstanceInSlot").Invoke(null,new object[]{slot,(byte)0});
            NativeCompanionNavigationChecks.InitializeTarget(enemy,slot,owner.Center+new Vector2(144,0));
            var parent=enemy.GetSpawnSource_ForProjectile();
            Require(parent is EntitySource_Parent origin && origin.Entity==enemy,"native parent for demand checks");
            Projectile Emit()=>Main.projectile[Projectile.NewProjectile(parent,enemy.Center,new Vector2(-18,0),
                ProjectileID.FlamingWood,8,0,Main.myPlayer)];
            Projectile Birth(string label,bool expected,bool fishing=false,bool measure=false)
            {
                long before=Snapshots();
                int start=defenseSourceCalls;
                var shot=Emit();
                Require(shot.active && shot.hostile && shot.damage>0,"hostile birth at "+label);
                int calls=defenseSourceCalls-start;
                var actual=source(shot);
                bool background=(bool)Get(crew,"WantsFishingBackground");
                Console.WriteLine($"DEFENSE DEMAND {label} shot={shot.whoAmI}/{shot.key} calls={calls} known={actual==enemy} background={background}");
                Check(calls==(expected?1:0) && actual==(expected?enemy:null) && background==fishing,label);
                if(measure) Check(MeasureDefenseHook(label,hook,parent,Emit(),expected),"steady calls at "+label);
                Check(Snapshots()==before,"birth built a snapshot at "+label);
                return shot;
            }
            var nearby=Activator.CreateInstance(host.GetType().GetNestedType("NearbySites",F),true);
            object Choice(object actor,object site=null)=>Call(crew,"ReadConstruction",Get(actor,"Profile"),nearby,site,false);
            void Change(object actor,object site,bool start)
            {
                var choice=Choice(actor,site);
                Require(((Guid)Get(choice,"Job")==Guid.Empty)==start && Call(crew,"ChangeConstruction",choice)==null &&
                    (GetOptional(actor,"TaskWork")!=null)==start,"admit real construction transition start="+start);
            }
            object Join(Guid id)
            {
                Require((bool)Call(crew,"Join",id),"join for demand "+GetOptional(crew,"Feedback"));
                var player=(Player)Call(crew,"GetBody",id);
                player.Bottom=owner.Bottom;
                player.velocity=Vector2.Zero;
                player.statLife=player.statLifeMax;
                player.fallStart=player.fallStart2=43;
                Require((bool)Call(crew,"SetBehavior",id,new CompanionBehavior
                    { Follow=false,AttackEnabled=false,AutoTeleportEnabled=false,HealthRecoveryEnabled=false }),"standby before dispatch");
                return Call(crew,"Owned",player);
            }
            try
            {
                counter.Patch(record,prefix:new HarmonyMethod(typeof(NativeBlueprintBuildChecks),nameof(CountDefenseSource)));
                var actors=(IDictionary)Get(crew,"actors");
                Require(actors.Count==0 && Main.netMode==0,"start with no active companions");
                Birth("empty",false,measure:true).Kill();
                var a=Join(first);
                var siteA=Get(Choice(a),"Site");
                Change(a,siteA,true);
                Birth("one",true,measure:true).Kill();
                var b=Join(second);
                var profile=(CompanionProfile)Get(b,"Profile");
                var siteB=Get(Call(crew,"ReadConstruction",profile,nearby,siteA,true),"Site");
                Require(Get(siteA,"Blue")!=Get(siteB,"Blue"),"independent blue sites");
                Change(b,siteB,true);
                var live=Birth("two",true,measure:true);
                int key=(int)live.key;
                var body=(Player)Get(a,"Body");
                var peer=(Player)Get(b,"Body");
                // Both bodies see this one incoming shot on the next native
                // update. The second must reuse the first body's world scan.
                NativeToolExecutionChecks.Sample(context,input,new Vector2(480,540),false);
                NativeQuickItemChecks.BeginWorldStep();
                owner.Update(owner.whoAmI);
                long before=Snapshots();
                body.Update(body.whoAmI);
                long afterFirst=Snapshots();
                peer.Update(peer.whoAmI);
                long afterBoth=Snapshots();
                bool Listed(object actor)
                {
                    var order=Get(Get(Get(Get(actor,"TaskWork"),"Current"),"State"),"Order");
                    var threats=Get(order,"Threats");
                    Require((bool)Get(threats,"Danger"),"both builders see danger on first update");
                    return (bool)Call(threats,"Contains",enemy,(int)enemy.generation);
                }
                bool seenA=Listed(a),seenB=Listed(b);
                Console.WriteLine($"DEFENSE DEMAND first-update listed={seenA}/{seenB} snapshots={afterFirst-before}+{afterBoth-afterFirst}");
                Check(seenA && seenB && afterFirst==before+1 && afterBoth==afterFirst,"first-update shared observation");
                int previous=Main.ProjectileUpdateLoopIndex;
                try { Main.ProjectileUpdateLoopIndex=live.whoAmI; live.Update(live.whoAmI); }
                finally { Main.ProjectileUpdateLoopIndex=previous; }
                Call(context,"UpdateRuntime");
                constructionInputTail?.Invoke();
                Change(b,siteB,false);
                Birth("stop-latest",true).Kill();
                Check(source(live)==enemy,"one stop lost another worker's live source");
                Change(a,siteA,false);
                var idle=Birth("stop-last",false,measure:true);
                void Fish(bool on)=>Require((bool)Call(crew,"SetFishing",profile.OwnerId,second,on) &&
                    (bool)Call(crew,"IsFishing",profile.OwnerId,second)==on,"toggle fishing "+on);
                Fish(true);
                Birth("angler",true,true,true).Kill();
                Require(live.active && (int)live.key==key && idle.active,"same in-flight shots across activities");
                Check(source(live)==enemy && source(idle)==null,"retain known parent without backfilling idle shot");
                live.Kill();
                idle.Kill();
                Change(a,siteA,true);
                Birth("both-activities",true,true).Kill();
                Fish(false);
                Birth("stop-angler",true).Kill();
                var priorStop=Choice(a);
                Change(b,siteB,true);

                // Local actors with an in-memory relay model only the interval
                // after transport EOF and before the first receive pump.
                var connection=AccessTools.Field(b.GetType(),"Connection");
                Require(connection.GetValue(b)==null,"no external connection");
                using(var relay=(IDisposable)Activator.CreateInstance(connection.FieldType,BindingFlags.Instance|BindingFlags.NonPublic,
                    null,new object[]{new Action<byte[]>(_=>throw new InvalidOperationException("unexpected send")),new Action(()=>{})},null))
                try
                {
                    connection.SetValue(b,relay);
                    Call(relay,"ReceiveRelay",new byte[]{3,0,154});
                    Call(relay,"Disconnect","test EOF");
                    Require((bool)Get(relay,"Finished") && !(bool)Get(relay,"FinishedAndDrained"),"buffered before pump");
                    Birth("eof-with-peer",true).Kill();
                    Change(a,siteA,false);
                    Birth("eof-alone",false).Kill();
                    Require((bool)Call(crew,"Recall",second) && (bool)Get(b,"RecallAfterItemReceipt") &&
                        Get(b,"TaskWork")!=null,"still holding order only to drain");
                    Birth("drain-only",false).Kill();
                }
                finally { connection.SetValue(b,null); }
                Change(a,siteA,true);
                Birth("reassign",true).Kill();
                long generation=(long)Get(a,"Generation");
                Require((bool)Call(crew,"Recall",first) && (bool)Call(crew,"Recall",second),"close active and draining actors");
                Birth("detached",false).Kill();
                Until(context,input,()=>actors.Count==0 && (bool)Call(Get(crew,"profiles"),"IsSaved",first));
                a=Join(first);
                Require((long)Get(a,"Generation")!=generation && GetOptional(a,"TaskWork")==null,"rejoin as new idle generation");
                Birth("rejoin",false).Kill();
                Change(a,siteA,true);
                Require(Call(crew,"ChangeConstruction",priorStop)!=null,"stale stop rejected after rejoin");
                Birth("new-generation",true).Kill();
                Change(a,siteA,false);
                Birth("final-idle",false).Kill();
                Require(failures.Count==0,"shot demand mismatches: "+string.Join(", ",failures));
            }
            finally { counter.Unpatch(record,HarmonyPatchType.Prefix,counter.Id); }
        }

        // Cost only. Replay the bound postfix on a separate disposable shot,
        // never the birth used to judge source, permission, or handoff above.
        private static bool MeasureDefenseHook(string label,MethodInfo hook,IEntitySource parent,Projectile sample,bool expected)
        {
            var invoke=(Action<IEntitySource,int>)hook.CreateDelegate(typeof(Action<IEntitySource,int>));
            var allocated=(Func<long>)typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread")?.CreateDelegate(typeof(Func<long>));
            const int count=4096,rounds=5;
            for(int i=0;i<256;i++) invoke(parent,sample.whoAmI);
            long total=0,peak=0;
            var bytes=allocated?.Invoke();
            int calls=defenseSourceCalls;
            for(int n=0;n<rounds;n++)
            {
                long start=Stopwatch.GetTimestamp();
                for(int i=0;i<count;i++) invoke(parent,sample.whoAmI);
                long ticks=Stopwatch.GetTimestamp()-start;
                peak=Math.Max(peak,ticks);
                total+=ticks;
            }
            long? delta=allocated?.Invoke()-bytes;
            int observed=defenseSourceCalls-calls;
            Console.WriteLine($"DEFENSE COST {label} warm=256 batches={rounds}x{count} calls={observed} " +
                $"bytes={delta?.ToString()??"NA"} ticks={total} peakBatch={peak} frequency={Stopwatch.Frequency}");
            sample.Kill();
            return observed==(expected?count*rounds:0);
        }
    }
}
