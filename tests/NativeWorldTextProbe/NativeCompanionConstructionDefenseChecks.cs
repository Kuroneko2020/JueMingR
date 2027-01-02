using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using JueMingR.Features.Blueprint;
using JueMingR.Features.Fishing;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Utilities;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        private enum DefenseCase { Fishing, Idle, Stopped, Returned, AttackOff, Unknown, Reused, Blocked, ThroughWall, Paid, Cancel, Demand }

        // The ordinary fishing defense check always has an angler. Here the same
        // builder must have the same opportunity even when the other actor stops.
        private static void CompanionConstructionDefense(object context,object host,object tools,object input)
        {
            const int slot=116;
            var crew=Get(context,"Companions");
            var profiles=Get(crew,"profiles");
            Type HostType(string name)=>crew.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions."+name,true);
            var zones=HostType("CompanionZones");
            var field=HostType("CompanionThreatField");
            var reset=AccessTools.Method(field,"Reset");
            bool Editable()=>(bool)AccessTools.Property(zones,"CanEdit").GetValue(null);
            bool Forbidden()=>(bool)Get(AccessTools.Property(zones,"Current").GetValue(null),"ForbidBuild");
            void Forbid(bool value)
            {
                Until(context,input,Editable);
                if(Forbidden()!=value)
                {
                    Require((bool)AccessTools.Method(zones,"SetForbidBuild").Invoke(null,new object[]{value}),"change build permission");
                    Until(context,input,()=>Editable() && Forbidden()==value);
                }
            }
            Guid Create(string name)
            {
                Require((bool)Call(crew,"Create",name),"create defense profile "+GetOptional(crew,"Feedback"));
                return (Guid)Get(crew,"LastCreatedId");
            }

            var factory=typeof(Projectile).GetMethods().Single(m=>m.Name=="NewProjectile" && m.GetParameters().Length==13 &&
                m.GetParameters()[1].ParameterType==typeof(float));
            var hook=AccessTools.Method(HostType("CompanionHooks"),"FishingProjectileSource");
            Require(Harmony.GetPatchInfo(factory)?.Postfixes.Any(p=>p.PatchMethod==hook)==true,"native scalar shot-source postfix installed");
            Console.WriteLine($"DEFENSE B world={Main.ActiveWorldFileData.UniqueId} factory={factory} hook={hook.Name} seed=266");

            // Full construction already releases the recall-only stub. A separate
            // replay may still have it. Restore only the prefix we took away.
            var quick=new Harmony("JueMingR.Tests.QuickItemOutlets");
            var spawn=AccessTools.Method(typeof(Player),"Spawn");
            var recall=Harmony.GetPatchInfo(spawn)?.Prefixes.SingleOrDefault(p=>p.owner==quick.Id);
            var effects=new Harmony("JueMingR.Tests.ConstructionDefense");
            var oldSpawn=new Point(Main.spawnTileX,Main.spawnTileY);
            var oldRandom=Main.rand;
            var oldGore=Main.gore;
            var pools=(Main.projectile,Main.npc,Main.item);
            var human=Main.LocalPlayer;
            var old=(human.inventory,human.selectedItemState,human.position,human.velocity,human.statLife);
            var oldMain=Main.instance;
            var failures=new List<Exception>();
            bool? wasForbidden=null;
            using(NativeBlueprintWorldMatchChecks.EmptyWorld(host,200,160))
            try
            {
                // Keep previous demolition drops and entities out of Reset and
                // GrabItems. Advance the live session clock; never rewind it.
                human.inventory=old.inventory.Select(_=>new Item()).ToArray();
                human.selectedItemState=new Player.SelectedItemState(human);
                Main.npc=pools.npc.Select((_,i)=>new NPC{whoAmI=i}).ToArray();
                Main.item=pools.item.Select((_,i)=>new WorldItem{whoAmI=i}).ToArray();
                Main.projectile=pools.projectile.Select(_=>new Projectile()).ToArray();
                Main.rand=new UnifiedRandom(266);
                Reset(context,host,tools,input);
                Until(context,input,()=>Editable() && (bool)Get(profiles,"Ready"));
                wasForbidden=Forbidden();
                if(recall!=null) quick.Unpatch(spawn,recall.PatchMethod);
                // The CPU fixture has no light renderer. Preserve native motion,
                // tile collision, damage, and retirement of every projectile.
                effects.Patch(AccessTools.Method(typeof(Lighting),"AddLight",new[]{typeof(int),typeof(int),typeof(float),typeof(float),typeof(float)}),
                    prefix:new HarmonyMethod(typeof(NativeBlueprintBuildChecks),nameof(SkipOutlet)));
                if(Main.instance==null)
                {
                    Main.instance=(Main)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Main));
                    GC.SuppressFinalize(Main.instance);
                }
                Main.gore=oldGore.Select(_=>new Gore()).ToArray();
                Main.spawnTileX=70; Main.spawnTileY=42;
                Forbid(false);
                var first=Create("自卫甲");
                var second=Create("自卫乙");
                var asset=Asset(host,new CaptureCell{Layers=CaptureLayer.Tile,TileType=TileID.Stone},
                    new CaptureCell{X=1,Layers=CaptureLayer.Tile,TileType=TileID.Stone});
                foreach(DefenseCase sample in Enum.GetValues(typeof(DefenseCase)))
                {
                    Console.WriteLine(sample==DefenseCase.Demand?"DEFENSE DEMAND enter":"DEFENSE B enter="+sample);
                    Main.rand=new UnifiedRandom(266);
                    Main.projectile=pools.projectile.Select(_=>new Projectile()).ToArray();
                    Main.npc[slot]=new NPC{whoAmI=slot};
                    reset.Invoke(null,null);
                    try
                    {
                        var owner=Reset(context,host,tools,input);
                        owner.Bottom=new Vector2(65*16,43*16);
                        void PlaceSite(int x)
                        {
                            NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
                            Require((bool)Call(host,"Place",asset),"admit defense blueprint");
                            Until(context,input,()=>Get(host,"ProjectionMode").ToString()=="Following");
                            var candidate=Get(host,"ProjectionCandidate");
                            foreach(bool click in new[]{false,true})
                            {
                                Call(host,"AcceptWorldPointer",true,click,false,x,42,Main.maxTilesX,Main.maxTilesY);
                                Step(context,input);
                            }
                            Until(context,input,()=>Get(host,"ProjectionMode").ToString()=="Fixed" && Scene(host).Contains(candidate));
                        }
                        PlaceSite(67);
                        if(sample==DefenseCase.Demand) PlaceSite(62);
                        Until(context,input,()=>new[]{first,second}.All(id=>(bool)Call(profiles,"IsSaved",id)));
                        if(sample==DefenseCase.Demand)
                        {
                            DefenseDemand(context,host,input,crew,owner,first,second,field,slot,hook);
                            Console.WriteLine("PASS DEFENSE DEMAND");
                            continue;
                        }
                        Require((bool)Call(crew,"Join",first) && (bool)Call(crew,"Join",second),"join both defenders "+GetOptional(crew,"Feedback"));
                        DefenseEncounter(sample,context,host,input,crew,owner,(Player)Call(crew,"GetBody",first),
                            (Player)Call(crew,"GetBody",second),field,slot);
                        Console.WriteLine("PASS DEFENSE B "+sample);
                    }
                    catch(Exception error)
                    {
                        Console.Error.WriteLine("DEFENSE B failure "+sample+" "+error);
                        failures.Add(error);
                    }
                    finally
                    {
                        Main.npc[slot].active=false;
                        foreach(var id in new[]{first,second})
                            if((bool)Call(crew,"IsJoined",id)) Require((bool)Call(crew,"Recall",id),"retire defense actor");
                        Until(context,input,()=>new[]{first,second}.All(id=>!(bool)Call(crew,"IsJoined",id) && (bool)Call(profiles,"IsSaved",id)));
                        Call(host,"ClearProjection");
                        reset.Invoke(null,null);
                    }
                }
            }
            finally
            {
                try { if(wasForbidden.HasValue) Forbid(wasForbidden.Value); }
                finally
                {
                    (Main.projectile,Main.npc,Main.item)=pools;
                    (human.inventory,human.selectedItemState,human.position,human.velocity,human.statLife)=old;
                    Main.spawnTileX=oldSpawn.X; Main.spawnTileY=oldSpawn.Y;
                    Main.instance=oldMain; Main.gore=oldGore; Main.rand=oldRandom;
                    foreach(var method in effects.GetPatchedMethods().ToArray()) effects.Unpatch(method,HarmonyPatchType.All,effects.Id);
                    if(recall!=null) quick.Patch(spawn,prefix:new HarmonyMethod(recall.PatchMethod));
                }
            }
            if(failures.Count>0) ExceptionDispatchInfo.Capture(failures.FirstOrDefault(e=>!(e is JueMingR.Testing.BusinessAssertionException))??failures[0]).Throw();
        }

        private static void DefenseEncounter(DefenseCase sample,object context,object host,object input,object crew,
            Player owner,Player body,Player other,Type field,int slot)
        {
            const int bow=41,ammo=56,stone=8;
            bool wall=sample==DefenseCase.Blocked || sample==DefenseCase.ThroughWall;
            bool attack=sample!=DefenseCase.AttackOff && sample!=DefenseCase.Paid && sample!=DefenseCase.Cancel;
            bool fishing=sample!=DefenseCase.Idle;
            bool stop=sample==DefenseCase.Stopped || sample==DefenseCase.Returned;
            bool afterPayment=sample==DefenseCase.Paid;
            bool cancel=sample==DefenseCase.Cancel;
            bool unknown=sample==DefenseCase.Unknown || sample==DefenseCase.ThroughWall;
            bool replace=sample==DefenseCase.Reused;
            bool blocked=sample==DefenseCase.Blocked;
            var actor=Call(crew,"Owned",body);
            var peer=Call(crew,"Owned",other);
            var profile=(CompanionProfile)Get(actor,"Profile");
            var angler=(CompanionProfile)Get(peer,"Profile");
            var active=Get(crew,"actors") as System.Collections.IDictionary;
            Require(active.Count==2 && Main.netMode==0,"exactly two active local companions");
            foreach(var p in new[]{body,other})
            {
                foreach(var item in p.inventory.Concat(p.armor).Concat(p.miscEquips)) item.TurnToAir();
                p.Bottom=new Vector2((p==body?70.5f:55.5f)*16,43*16);
                p.statLife=p.statLifeMax;
                p.velocity=Vector2.Zero; p.fallStart=p.fallStart2=(int)(p.position.Y/16);
                p.selectedItemState.Select(0); p.selectedItemState.Update();
            }
            body.inventory[bow]=new Item(ItemID.WoodenBow);
            body.inventory[ammo]=new Item(ItemID.WoodenArrow){stack=30};
            body.inventory[stone]=new Item(ItemID.StoneBlock){stack=10};
            other.inventory[0]=new Item(ItemID.WoodFishingPole);
            other.inventory[55]=new Item(ItemID.Worm){stack=30};
            var hat=other.inventory[14]=new Item(ItemID.AnglerHat);
            Require((bool)Call(crew,"SetBehavior",profile.Id,new CompanionBehavior
                { Follow=false,AttackEnabled=attack,AutoTeleportEnabled=false,HealthRecoveryEnabled=false,
                    MainWeapons=new[]{new CompanionWeaponPreference(ItemID.WoodenBow,0,bow)} }) &&
                (bool)Call(crew,"SetBehavior",angler.Id,new CompanionBehavior
                { Follow=false,AttackEnabled=false,AutoTeleportEnabled=false,Fishing=new FishingOptions(equipment:true) }),
                "set attack permission before assigning work");
            for(int x=23;x<=52;x++)
            for(int y=43;y<58;y++)
            {
                Main.tile[x,y].ClearEverything();
                Main.tile[x,y].liquid=255;
            }
            if(wall) for(int y=34;y<43;y++) NativeToolsChecks.Tile(75,y,TileID.Stone);

            // Native order: players once, one controlled NPC emission, projectiles
            // once, then the host's Main.Update postfix. Omit the NPC AI decision.
            NPC enemy=null;
            Projectile shot=null;
            var arrows=new HashSet<int>();
            bool interrupted=false,defenseFrame=false;
            int sentAt=0;
            int loss=0;
            bool crossed=false;
            void Frame(Action afterPlayers=null)
            {
                defenseFrame=false;
                NativeToolExecutionChecks.Sample(context,input,new Vector2(480,540),false);
                NativeQuickItemChecks.BeginWorldStep();
                owner.Update(owner.whoAmI);
                body.Update(body.whoAmI);
                other.Update(other.whoAmI);
                afterPlayers?.Invoke();
                int previous=Main.ProjectileUpdateLoopIndex;
                try
                {
                    for(int i=0;i<Main.maxProjectiles;i++)
                    {
                        var p=Main.projectile[i];
                        if(!p.active) continue;
                        Main.ProjectileUpdateLoopIndex=i;
                        bool arrow=p.owner==body.whoAmI && p.type==ProjectileID.WoodenArrowFriendly;
                        // Count native births independently of ammo. A free miss
                        // must fail too, and a flying arrow is still one shot.
                        if(arrow && arrows.Add((int)p.key))
                        {
                            Console.WriteLine($"DEFENSE B {sample} arrow@{sentAt}={p.whoAmI}/{p.key} ammo={body.inventory[ammo].stack}");
                            Require(defenseFrame && body.selectedItem==bow,
                                "only this builder's defense may launch a wooden arrow");
                        }
                        int life=enemy?.life??0;
                        p.Update(i);
                        if(arrow) loss+=life-enemy.life;
                        if(p==shot && p.Center.X<75*16) crossed=true;
                    }
                }
                finally { Main.ProjectileUpdateLoopIndex=previous; }
                Call(context,"UpdateRuntime");
                constructionInputTail?.Invoke();
            }

            bool IsFishing()=>(bool)Call(crew,"IsFishing",angler.OwnerId,angler.Id);
            bool Ending()=>(bool)Get(Get(peer,"FishingLine"),"Ending");
            void Fish(bool state)=>Require((bool)Call(crew,"SetFishing",angler.OwnerId,angler.Id,state) &&
                IsFishing()==state,$"admit angler activity={state} hp={other.statLife}/{body.statLife} status={Get(peer,"Status")} {GetOptional(crew,"Feedback")}");
            var siteFeet=owner.Bottom;
            owner.Bottom=other.Bottom;
            for(int n=0;n<8;n++) Frame();
            if(fishing) Fish(true);
            for(int n=0;n<120;n++) Frame();
            if(fishing) Require(NativeCompanionFishingLineChecks.WetBobber(other)!=null && ReferenceEquals(other.armor[0],hat),
                $"peer is actually fishing feet={other.Bottom} hat={other.armor[0].type} status={Get(peer,"Status")}");
            if(sample==DefenseCase.Returned)
            {
                Fish(false);
                Require((bool)Call(crew,"SetManualFollow",angler.OwnerId,angler.Id,false),"stand by at the original bank");
                for(int n=0;n<120 && Ending();n++) Frame();
                Require(!Ending() && ReferenceEquals(other.inventory[14],hat) && NativeCompanionFishingLineChecks.OwnedBobber(other)==null,
                    "settled line before the next shot");
            }
            owner.Bottom=siteFeet;
            var nearby=Activator.CreateInstance(host.GetType().GetNestedType("NearbySites",F),true);
            object Choice()=>Call(crew,"ReadConstruction",profile,nearby,null,false);
            void Change()=>Require(Call(crew,"ChangeConstruction",Choice())==null,"real work order transition");
            for(int n=0;n<4 && GetOptional(crew,"tacticalPlanningActor")!=peer;n++) Frame();
            Require(Get(crew,"tacticalPlanningActor")==peer,"same planning phase before dispatch");
            Change();
            var job=Get(actor,"TaskWork");
            var order=Get(Get(Get(job,"Current"),"State"),"Order");
            var threats=Get(order,"Threats");
            var combat=Get(actor,"Combat");
            // Missing nullable fields must never pass an absence check.
            var handField=AccessTools.Field(actor.GetType(),"TaskWorldHand");
            var travelField=AccessTools.Field(actor.GetType(),"TaskTravel");
            var dangerField=AccessTools.Field(order.GetType(),"LastThreat");
            object Hand()=>handField.GetValue(actor);
            bool Defending()=>dangerField.GetValue(order)!=null;
            int Stones()=>body.inventory[stone].stack;
            int Done()=>Enumerable.Range(67,2).Count(x=>Main.tile[x,42].active() && Main.tile[x,42].type==TileID.Stone);
            bool Planning()=>ReferenceEquals(GetOptional(crew,"tacticalPlanningActor"),actor);
            Require(!Defending() && Hand()==null && Done()==0 && Stones()==10 && !(bool)Get(order,"Recalling"),"fresh job without a prior attacker");
            Main.rand=new UnifiedRandom(266);
            NPC Spawn(Vector2 center)
            {
                var npc=(NPC)AccessTools.Method(typeof(NPC),"NewNPCInstanceInSlot").Invoke(null,new object[]{slot,(byte)0});
                NativeCompanionNavigationChecks.InitializeTarget(npc,slot,center);
                return npc;
            }
            object Source()=>AccessTools.Method(field,"ShotEnemy").Invoke(null,new object[]{shot});
            bool recognized=false;
            Vector2 feet=body.Bottom;
            int paid=0;
            void Emit()
            {
                if(afterPayment && Stones()==10) return;
                paid=10-Stones();
                Require(paid==(afterPayment?1:0) && Done()==paid && (afterPayment ?
                    Hand()!=null && (bool)Get(Hand(),"Submitted") : Hand()==null),"intervene at native payment boundary");
                if(sample==DefenseCase.Stopped) Fish(false);
                Require(IsFishing()==(fishing && !stop) && (bool)Get(crew,"WantsFishingBackground")==IsFishing(),"activity at shot birth");
                Require(Ending()==(sample==DefenseCase.Stopped) && body.Bottom==new Vector2(1128,688) &&
                    other.Bottom==new Vector2(888,688) && body.velocity==Vector2.Zero,"same stationary pair at birth, distinguish returning gear");
                feet=body.Bottom;
                enemy=Spawn(body.Center+new Vector2(176,0));
                bool clear=Collision.CanHitLine(body.position,body.width,body.height,enemy.position,enemy.width,enemy.height);
                Require(clear!=wall && !enemy.Hitbox.Intersects(body.Hitbox) && !Main.projectile.Any(p=>p.active && p.hostile),
                    "one remote emitter with the selected terrain");
                IEntitySource source=unknown?(IEntitySource)new EntitySource_WorldEvent():enemy.GetSpawnSource_ForProjectile();
                Require(unknown || source is EntitySource_Parent parent && parent.Entity==enemy,"native NPC parent");
                shot=Main.projectile[Projectile.NewProjectile(source,enemy.Center,new Vector2(-18,0),
                    blocked?ProjectileID.DeathLaser:ProjectileID.FlamingWood,8,0,Main.myPlayer)];
                Require(shot.active && shot.hostile && !shot.friendly && shot.tileCollide==blocked,"actual hostile shot");
                recognized=ReferenceEquals(Source(),enemy);
                int gen=enemy.generation;
                if(replace)
                {
                    var previous=enemy;
                    previous.active=false;
                    enemy=Spawn(previous.Center);
                    Require(enemy.generation!=gen && enemy!=previous && Source()==null,"old shot cannot authorize the replacement");
                }
                Console.WriteLine($"DEFENSE B {sample} job={Get(job,"Id")} worker={body.whoAmI}@{feet} peer={other.whoAmI}@{other.Bottom} " +
                    $"fishing={IsFishing()} ending={Ending()} attack={attack} clear={clear} paid={paid} parent={!unknown} " +
                    $"npc={slot}/{gen}->{enemy.generation} shot={shot.whoAmI}/{shot.key}/{shot.type} source={recognized}");
            }

            for(int n=0;shot==null && n<180;n++) Frame(Emit);
            Require(shot!=null,"hostile projectile reached the intended intervention stage");
            int key=(int)shot.key;
            int dodge=-1,threat=-1,opportunities=0,lastProgress=0,gap=0;
            bool listed=false,allowed=false,chosen=false;
            var nav=Get(Get(actor,"Behavior"),"Navigator");
            int workerLife=body.statLife;
            object prior=Hand();
            int completed=paid;
            int released=-1;
            var ownerLife=owner.statLife;
            var peerLife=other.statLife;
            for(int n=1;n<=360;n++)
            {
                sentAt=n;
                bool free=!body.UsingOrReusingItem && body.itemTime<=0 && Hand()==null && !body.channel;
                bool turn=Planning();
                Frame(()=>
                {
                    defenseFrame=!interrupted && Defending();
                    // Retired orders retain their last sample. Stop reading that
                    // sample, but keep checking the hand and inventory through
                    // the entire defense tail, including after the NPC exits.
                    if(!interrupted && (bool)Get(threats,"Danger"))
                    {
                        if(threat<0) threat=n;
                        if(n==1 && attack && !unknown && !replace) Require(turn && free,"same first unoccupied tactical turn");
                        Require(shot.active && (int)shot.key==key && !enemy.Hitbox.Intersects(body.Hitbox),
                            $"danger from the original live projectile n={n} live={shot.active} at={shot.Center} actor={body.Center} npc={enemy.Center} " +
                            $"key={(int)shot.key}/{key} old={GetOptional(order,"LastThreat")} now={Main.GameUpdateCount}");
                        // Movement after impact (knockback) or after cancellation
                        // (following) cannot prove evasive input. This fixed shot
                        // approaches from the right. A later hit is still legal.
                        if(dodge<0 && Defending() && (bool)Get(nav,"TemporaryControl") && body.statLife==workerLife &&
                            shot.velocity.X<0 && shot.Left.X>body.Right.X &&
                            (body.controlJump && body.velocity.Y<0 && body.Bottom.Y<feet.Y ||
                             body.controlLeft && !body.controlRight && body.velocity.X<0 && body.Bottom.X<feet.X))
                        {
                            dodge=n;
                            Console.WriteLine($"DEFENSE B {sample} dodge@{n} left={body.controlLeft} jump={body.controlJump} " +
                                $"feet={body.Bottom} velocity={body.velocity} clearance={shot.Left.X-body.Right.X} hp={workerLife}");
                        }
                        if(turn && free) opportunities++;
                        listed|=(bool)Call(threats,"Contains",enemy,(int)enemy.generation);
                        allowed|=(bool)Call(crew,"TargetCurrent",actor,enemy,(int)enemy.generation);
                        var choice=Get(combat,"Choice");
                        chosen|=ReferenceEquals(GetOptional(choice,"Target"),enemy) && ReferenceEquals(GetOptional(choice,"Weapon"),body.inventory[bow]);
                    }
                    var hand=Hand()??prior;
                    if(interrupted || Defending())
                    {
                        Require(Stones()==10-paid && Done()==paid &&
                            (hand==null || (uint)Get(hand,"NativeAt")!=Main.GameUpdateCount),"no fresh native construction during danger");
                    }
                    prior=Hand();
                });
                Require(arrows.Count==30-body.inventory[ammo].stack,"ordinary bow pays once per observed arrow");
                if(cancel && !interrupted && dodge>0)
                {
                    Require(Defending(),"stop while danger owns the order");
                    Change();
                    interrupted=true;
                }
                // Retire the isolated emitter after its single shot and the
                // response window, before ordinary following can engage it.
                if(interrupted || n==36) enemy.active=false;
                // Terminate the incoming projectile only after it passed the
                // worker. Do not make the human or the angler a second victim.
                if(shot.active && (int)shot.key==key && shot.Center.X<feet.X-50 && shot.Center.X<body.Left.X-16) shot.Kill();
                if(!interrupted && threat>=0 && !Defending() && released<0) released=n;
                if(threat>=0 && Done()>paid) Require(released>threat,"only resume building after the threat and hand release");
                int progress=10-Stones();
                gap=Math.Max(gap,n-lastProgress);
                if(progress!=completed && progress==Done()) { lastProgress=n; completed=progress; }
                if(n>=80 && GetOptional(actor,"TaskWork")==null && Hand()==null) break;
            }
            if(IsFishing()) Fish(false);
            for(int n=0;n<120 && (Ending() || NativeCompanionFishingLineChecks.OwnedBobber(other)!=null);n++) Frame();
            var result=(string)Call(crew,"ConstructionResult",profile);
            int spent=30-body.inventory[ammo].stack;
            Console.WriteLine($"DEFENSE B {sample} danger={threat} dodge={dodge} listed={listed} legal={allowed} readyTurns={opportunities} " +
                $"bow={chosen} arrows={arrows.Count} spent={spent} hit={loss} crossed={crossed} release={released} " +
                $"state={Get(job,"State")} done={Done()} debit={10-Stones()} slot={body.selectedItem} gap={gap} result={result}");
            Require(!body.dead && !other.dead && !Ending() && NativeCompanionFishingLineChecks.OwnedBobber(other)==null &&
                ReferenceEquals(other.inventory[14],hat) && ownerLife==owner.statLife && other.statLife==peerLife,
                $"only the worker may be hit, peer returns exact gear hp={owner.statLife}/{other.statLife}/{body.statLife} ending={Ending()} hat={other.inventory[14].type}");
            Require((string)Get(job,"State")== (cancel?"cancelled":"succeeded") &&
                result.Contains(cancel?"已停止施工":"已搭建完成") && body.selectedItem==(arrows.Count>0?bow:0) &&
                !body.selectedItemState.HasBufferedChange && Hand()==null && travelField.GetValue(actor)==null &&
                GetOptional(actor,"TaskWork")==null && (int)Call(crew,"EffectiveFollow",profile)==1 &&
                Done()==(cancel?0:2) && Stones()==(cancel?10:8) && !Main.tile[66,42].active() && !Main.tile[69,42].active(),
                "settle paid work once and finish only missing tiles, or leave a stopped job untouched");
            Require(blocked ? !shot.active && !crossed && threat<0 && dodge<0 : threat>=0 && crossed && dodge>=threat && (cancel || released>threat),
                "wall stops a laser but allows flaming wood and actual evasion");
            Require(loss==enemy.lifeMax-enemy.life && spent==arrows.Count,"attribute every hit and arrow to the builder");
            Require(!fishing || stop || recognized==!unknown,"parent available before reuse, terrain or attack setting takes effect");
            if(!attack) Require(listed && allowed,"attack disabled independently of the admitted shooter");
            if(attack && !blocked && !unknown && !replace)
                Require(opportunities>0 && recognized && listed && allowed && chosen && arrows.Count>0 && loss>0,
                    "same open shot must preserve source and real counterattack regardless of peer fishing: "+sample);
            else
                Require(arrows.Count==0 && loss==0 && (!unknown || !recognized) && (!(blocked || unknown || replace) || !listed && !allowed),
                    "no blind, blocked or forbidden attack");
        }
    }
}
