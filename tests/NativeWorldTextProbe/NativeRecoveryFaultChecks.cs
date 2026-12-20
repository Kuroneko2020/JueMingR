using System;
using System.Linq;
using System.IO;
using System.Reflection;
using HarmonyLib;
using JueMingR.Features.Recovery;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.IO;
using Terraria.Social;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeRecoveryFaultChecks
    {
        private const BindingFlags Flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        private static int fault;
        internal static void Run(object context)
        {
            object host=Get(context,"Recovery"),input=Get(context,"Input"),nurse=Get(host,"Nurse"),tax=Get(host,"Tax");
            var settings=(RecoverySettings)Get(host,"Services");var p=Main.LocalPlayer;
            var patch=new Harmony("JueMingR.Tests.RecoveryFaults");
            Patch(patch,typeof(Main).GetMethod("GetNurseHealCost",Flags),nameof(Quote));
            Patch(patch,typeof(Player).GetMethod("QuickHeal",Flags),nameof(Healed));
            patch.Patch(typeof(Player).GetMethod("QuickMana",Flags),
                prefix:new HarmonyMethod(typeof(NativeRecoveryFaultChecks),nameof(BeforeMana)));
            Patch(patch,typeof(Player).GetMethod("QuickBuff",Flags),nameof(Buffed));
            Patch(patch,typeof(Main).GetMethod("NPCChatText_DoNurseHeal",Flags),nameof(Treated));
            Patch(patch,typeof(Player).GetMethod("BuyItem",Flags),nameof(Paid));
            Patch(patch,typeof(Item).GetMethods(Flags).Single(m=>m.Name=="NewItem" && m.GetParameters().Length==9),nameof(Requested));
            Patch(patch,typeof(Main).GetMethod("NPCChatText_DoTaxCollector",Flags),nameof(Portrait));
            try
            {
                Action reset=()=>{p.SetTalkNPC(-1);Main.npcChatText="";p.statLife=400;p.discountAvailable=false;p.mouseInterface=false;Call(nurse,"Reset");Main.npc[0].position=p.position+new Vector2(30,0);Call(Get(context,"nativeNpcs"),"BeginTick");};
                reset();NativeRecoveryChecks.Save(settings,new RecoveryOptions(nurse:true));fault=1;
                NativeRecoveryChecks.Frame(host,input,1400);
                Require(p.talkNPC==1 && p.currentShoppingSettings.PriceAdjustment==.42f,"quote never overwrites a later manual shopping context");
                reset();long funds=NativeRecoveryServiceChecks.Total(p);fault=2;NativeRecoveryChecks.Frame(host,input,1500);
                Require(p.statLife==400 && NativeRecoveryServiceChecks.Total(p)==funds,"payment boundary rechecks actual target range after native quote");
                reset();p.statLife=499;p.discountAvailable=true;NativeRecoveryChecks.Frame(host,input,1600);
                Require(p.statLife==499 && NativeRecoveryServiceChecks.Total(p)==funds && p.talkNPC==0,"real zero-cost nurse keeps vanilla dialog without fabricated heal");
                long calls=(long)Get(nurse,"NativeCalls");p.SetTalkNPC(-1);Main.npcChatText="";
                for(ulong t=1660;t<1900;t+=60)NativeRecoveryChecks.Frame(host,input,t);
                Require((long)Get(nurse,"NativeCalls")==calls,"same zero quote cannot loop after manual close");
                reset();fault=3;funds=NativeRecoveryServiceChecks.Total(p);NativeRecoveryChecks.Frame(host,input,2000);
                long paid=NativeRecoveryServiceChecks.Total(p);Require(paid<funds && p.statLife==400 && p.talkNPC==0 && (bool)Get(nurse,"unsettledNeed"),"post-payment fault protects real debit and retains dialog");
                Call(host,"Set",2,0);NativeQuickItemChecks.Until(()=>{Call(host,"Poll");return !settings.Busy;});
                NativeRecoveryChecks.Save(settings,new RecoveryOptions(nurse:true));p.SetTalkNPC(-1);Main.npcChatText="";
                for(ulong t=2100;t<2400;t+=60)NativeRecoveryChecks.Frame(host,input,t);
                Require(NativeRecoveryServiceChecks.Total(p)==paid,"toggle and close cannot retry unknown nurse debit");
                var ownership=(JueMingR.Platform.Items.ItemOperationOwnership)Get(Get(host,"Items"),"Ownership");
                Require(!ownership.AnyProtected && !ownership.SaleBlocked,"unknown treatment leaves no payment, sale or change lease");
                p.SetTalkNPC(0);Main.npcChatText="manual nurse";
                int manualPrice=Main.GetNurseHealCost();Main.NPCChatText_DoNurseHeal(manualPrice);
                Call(host,"Poll");
                Require(manualPrice>0 && p.statLife==500 && p.talkNPC==0 && paid-NativeRecoveryServiceChecks.Total(p)==manualPrice &&
                    !(bool)Get(nurse,"unsettledNeed"),"a real manual heal retires the need while the dialog still blocks automation");
                paid=NativeRecoveryServiceChecks.Total(p);
                p.SetTalkNPC(-1);Main.npcChatText="";
                p.statLife=400;fault=6;NativeRecoveryChecks.Frame(host,input,2460);
                Require(fault==0 && p.statLife==500 && NativeRecoveryServiceChecks.Total(p)<paid &&
                    !(bool)Get(nurse,"unsettledNeed") && !ownership.AnyProtected && ((string)Get(host,"Error")).Contains("完成治疗"),
                    "a separate injury is treated and paid once, with completed effects recognized even when native feedback throws");
                Main.gameMenu=true;Call(context,"UpdateRuntime");Main.gameMenu=false;Call(context,"UpdateRuntime");NativeQuickItemChecks.Sample(input,new Microsoft.Xna.Framework.Input.Keys[0]);NativeQuickItemChecks.Sample(input,new Microsoft.Xna.Framework.Input.Keys[0]);Call(Get(context,"nativeNpcs"),"BeginTick");
                NativeRecoveryChecks.Save(settings,new RecoveryOptions(tax:true));Call(tax,"Reset");p.SetTalkNPC(-1);Main.npcChatText="";p.taxMoney=12345;fault=4;
                NativeRecoveryChecks.Frame(host,input,2500);Require(p.taxMoney==12345 && (bool)Get(tax,"unconfirmed"),"actual first world-coin request fault retains unknown cycle; fault="+fault+" admit="+Call(host,"Admit",p)+" tax="+p.taxMoney+" error="+GetOptional(tax,"LastFailure"));
                calls=(long)Get(tax,"NativeCalls");
                p.SetTalkNPC(-1);Main.npcChatText="";
                Main.gameMenu=true;Call(context,"UpdateRuntime");Main.gameMenu=false;Call(context,"UpdateRuntime");
                NativeQuickItemChecks.Sample(input,new Microsoft.Xna.Framework.Input.Keys[0]);NativeQuickItemChecks.Sample(input,new Microsoft.Xna.Framework.Input.Keys[0]);Call(Get(context,"nativeNpcs"),"BeginTick");
                NativeRecoveryChecks.Frame(host,input,2550);
                Require((long)Get(tax,"NativeCalls")==calls && p.taxMoney==12345,"same character re-entry cannot replay an unsettled native world drop");
                p.taxMoney+=500;p.SetTalkNPC(-1);Main.npcChatText="";
                for(ulong t=2560;t<2800;t+=60)NativeRecoveryChecks.Frame(host,input,t);
                Require((long)Get(tax,"NativeCalls")==calls,"balance growth never replays partial tax request");
                p.taxMoney=0;Call(host,"Poll");p.taxMoney=12345;fault=5;NativeRecoveryChecks.Frame(host,input,2900);
                Require(p.taxMoney==0 && p.talkNPC==1,"fault after native settlement retains dialog but observes zero immediately");
                p.taxMoney=100;Call(host,"Poll");p.SetTalkNPC(-1);Main.npcChatText="";NativeRecoveryChecks.Frame(host,input,3000);
                Require(p.taxMoney==0,"tax growth before next poll does not hide already observed settlement");
                NativeRecoveryChecks.Save(settings,new RecoveryOptions());
                var potions=(RecoverySettings)Get(host,"Potions");
                foreach(Item item in p.inventory)item.TurnToAir();
                p.inventory[3].SetDefaults(188);p.inventory[3].stack=3;p.statLife=400;p.potionDelay=0;
                NativeRecoveryChecks.Save(potions,new RecoveryOptions(2));fault=7;
                NativeRecoveryChecks.Frame(host,input,3100);
                Require(fault==0 && p.statLife==500 && p.inventory[3].stack==2 && p.potionDelay>0 && !ownership.IsProtected(3),"post-heal failure preserves real health, cooldown and consumption without a slot lease");
                Item earlier=p.inventory[3];p.inventory[4]=earlier;p.inventory[3]=new Item();p.statLife=400;p.potionDelay=0;
                NativeRecoveryChecks.Frame(host,input,3101);
                Require(earlier.stack==2 && p.statLife==400,"a moved interrupted potion does not replay");
                p.QuickHeal();
                Require(earlier.stack==1 && p.statLife==500 && p.potionDelay>0,"manual H remains available for the disputed potion");
                p.statLife=400;p.potionDelay=0;
                p.inventory[3].SetDefaults(188);p.inventory[3].stack=2;NativeRecoveryChecks.Frame(host,input,3102);
                Require(p.statLife==500 && p.inventory[3].stack==1 && earlier.stack==1,"a new same-slot potion is usable");
                p.inventory[0].SetDefaults(112);p.inventory[0].mana=20;p.selectedItemState.Select(0);p.selectedItemState.Update();
                p.statMana=19;p.statManaMax2=200;p.manaCost=1;p.potionDelay=p.manaPotionDelay=0;
                var mana=p.inventory[6]=new Item(ItemID.ManaPotion){stack=3};
                NativeRecoveryChecks.Save(potions,new RecoveryOptions(mana:true));fault=9;
                NativeRecoveryChecks.Frame(host,input,3103);NativeRecoveryChecks.Frame(host,input,3104);
                Require(fault==0 && mana.stack==3 && p.statMana==19 && p.manaPotionDelay==0 && !ownership.AnyProtected,
                    "pre-consumption fault without writes does not loop or retain a lease");
                p.QuickMana();
                Require(mana.stack==2 && p.statMana>19,"manual J still consumes the interrupted source");
                p.statMana=19;p.manaPotionDelay=0;
                p.inventory[7]=new Item(ItemID.ManaPotion){stack=2};
                NativeRecoveryChecks.Frame(host,input,3105);
                Require(p.statMana>19 && mana.stack==2 && p.inventory[7].stack==1,"next independent automatic mana source");
                p.inventory[6]=new Item();p.inventory[7]=new Item();
                NativeRecoveryChecks.Save(potions,new RecoveryOptions());
                var buffs=(RecoverySettings)Get(host,"Buffs");
                p.ClearBuff(BuffID.Ironskin);p.inventory[2]=new Item(ItemID.IronskinPotion){stack=3};
                NativeRecoveryChecks.Save(buffs,new RecoveryOptions(buffs:true,allowedBuffs:new[]{(int)ItemID.IronskinPotion}));
                fault=8;
                NativeRecoveryChecks.Frame(host,input,3200);
                Require(fault==0 && p.inventory[2].stack==2 && p.FindBuffIndex(BuffID.Ironskin)>=0 && !ownership.AnyProtected,
                    "post-buff interruption retains both the real effect and the debit");
                p.ClearBuff(BuffID.Ironskin);
                NativeRecoveryChecks.Frame(host,input,3250);
                Require(p.inventory[2].stack==2 && p.FindBuffIndex(BuffID.Ironskin)<0,"no repeated use after interrupted buff");
                p.QuickBuff();
                Require(p.inventory[2].stack==1 && p.FindBuffIndex(BuffID.Ironskin)>=0,"manual B still uses the old provider");
                p.ClearBuff(BuffID.Ironskin);
                p.inventory[5]=new Item(ItemID.IronskinPotion){stack=2};
                NativeRecoveryChecks.Frame(host,input,3300);
                Require(p.inventory[2].stack==1 && p.inventory[5].stack==1 && p.FindBuffIndex(BuffID.Ironskin)>=0,
                    "next independent automatic buff succeeds");
                NativeRecoveryChecks.Save(buffs,new RecoveryOptions());
                NativeFaultReportChecks.Drain(Get(Get(host,"Items"),"BusinessReport"));
                var records=Directory.GetFiles(Path.Combine((string)Get(context,"gameDirectory"),"JueMingRData","diagnostics","faults"))
                    .Select(File.ReadAllText).ToArray();
                Require(records.Any(t=>t.Contains("phase=heal") && t.Contains("first=NativeWorldTextProbe.NativeRecoveryFaultChecks+AfterHealFailure ") && t.Contains(".QuickHeal") && t.Contains("outcome=effect-observed")) &&
                    records.Any(t=>t.Contains("phase=buff") && t.Contains("first=NativeWorldTextProbe.NativeRecoveryFaultChecks+AfterBuffFailure ") && t.Contains(".QuickBuff") && t.Contains("outcome=unconfirmed")),"first exceptions identify both actual providers");
                Require(records.Any(t=>t.Contains("phase=mana") && t.Contains("+BeforeManaFailure ") &&
                    t.Contains(".QuickMana") && t.Contains("outcome=unconfirmed")),"pre-consumption error preserves first origin");
                CheckServiceCreation(context,host);
                Console.WriteLine("PASS G07 faults: native zero price, context takeover, payment range, post-debit hold, partial tax and observed-zero recovery.");
            }
            finally{fault=0;foreach(var method in patch.GetPatchedMethods().ToArray())patch.Unpatch(method,HarmonyPatchType.All,patch.Id);p.discountAvailable=false;p.SetTalkNPC(-1);Main.npcChatText="";NativeRecoveryChecks.Save(settings,new RecoveryOptions());}
        }
        private static void Patch(Harmony patch,MethodInfo method,string name){patch.Patch(method,postfix:new HarmonyMethod(typeof(NativeRecoveryFaultChecks).GetMethod(name,Flags)));}
        private static void Quote()
        {
            var p=Main.LocalPlayer;
            if(fault==1 && p.talkNPC<0){fault=0;p.SetTalkNPC(1);p.currentShoppingSettings.PriceAdjustment=.42f;}
            else if(fault==2 && p.talkNPC==0){fault=0;Main.npc[0].position+=new Vector2(5000,0);}
        }
        private sealed class AfterHealFailure : InvalidOperationException { }
        private sealed class BeforeManaFailure : InvalidOperationException { }
        private static void BeforeMana(){if(fault==9){fault=0;throw new BeforeManaFailure();}}
        private sealed class AfterBuffFailure : InvalidOperationException { }
        private static void Healed(){if(fault==7){fault=0;throw new AfterHealFailure();}}
        private static void Buffed(){if(fault==8){fault=0;throw new AfterBuffFailure();}}
        private static bool SkipSave()=>false;
        private static void CheckServiceCreation(object context,object host)
        {
            var achievements=typeof(Main).GetField("_achievements",Flags);
            var prior=achievements.GetValue(Main.instance);
            var active=Main.ActivePlayerFileData;
            var oldProvider=SocialAPI.Cloud;
            bool maps=Main.mapEnabled;
            var patch=new Harmony("JueMingR.Tests.ServiceCreation");
            var writer=AccessTools.Method(typeof(Player),"InternalSavePlayerFile");
            var receipts=new[]{Get(Get(host,"Tax"),"Receipts"),Get(Get(host,"Nurse"),"Receipts")};
            void Expect(PlayerFileData file,bool held)
            {
                Main.ActivePlayerFileData=file;
                foreach(var record in receipts)
                {
                    object[] args={file.Player,false};
                    Require((bool)Call(record,"Bind",args) && (bool)args[1]==held,"service eligibility on native creation held="+held);
                }
            }
            try
            {
                Require(Main.PlayerPath.StartsWith(Terraria.Program.SavePath,StringComparison.OrdinalIgnoreCase) &&
                    Main.LocalFavoriteData.Path.StartsWith(Terraria.Program.SavePath,StringComparison.OrdinalIgnoreCase),
                    "local player and favorites files isolated");
                Directory.CreateDirectory(Main.PlayerPath);
                Main.mapEnabled=false;
                achievements.SetValue(Main.instance,new Terraria.Achievements.AchievementManager());
                foreach(bool cloud in new[]{false,true})
                {
                    var memory=new NativePlayerRenameChecks.MemoryCloud{EnabledByDefault=true};
                    SocialAPI.Cloud=cloud?memory:null;
                    var player=new Player{name="Service229"};
                    string path=Main.GetPlayerPathFromName(player.name,cloud);
                    var old=new PlayerFileData(path,cloud){Player=new Player{name=player.name}};
                    old.SetPlayTime(TimeSpan.FromHours(5));
                    Expect(old,false);
                    foreach(var record in receipts)Call(record,"Remember");
                    var rollback=new PlayerFileData(path,cloud){Player=new Player{name="renamed"}};
                    Expect(rollback,true);
                    foreach(var record in receipts)Call(record,"Settle");
                    Expect(active,false);Expect(old,true);
                    if(cloud)memory.Mode=1;
                    else patch.Patch(writer,prefix:new HarmonyMethod(typeof(NativeRecoveryFaultChecks),nameof(SkipSave)));
                    try{Expect(PlayerFileData.CreateAndSave(player),true);}
                    finally{patch.Unpatch(writer,HarmonyPatchType.All,patch.Id);memory.Mode=0;}
                    var created=PlayerFileData.CreateAndSave(player);
                    Require(created.Path==path && created.IsCloudSave==cloud &&
                        (cloud?memory.GetFileSize(path)>0:File.Exists(path)),"real native save into reused identity");
                    Expect(created,false);
                    var loaded=Player.LoadPlayer(path,cloud);
                    Expect(loaded,false);
                    if(!cloud)CheckNewServiceUser(context,host,loaded,active,prior);
                }
                CheckMoves(context,host,active,prior,receipts,Expect);
            }
            finally
            {
                SocialAPI.Cloud=oldProvider;Main.ActivePlayerFileData=active;Main.mapEnabled=maps;
                achievements.SetValue(Main.instance,prior);
            }
        }
        private static string syntheticSource;
        private static bool NoRecycleBin(string __0,bool __1)
        {
            if(__1)return true;
            Require(syntheticSource!=null && __0==syntheticSource && Path.GetFullPath(__0).StartsWith(
                Path.GetFullPath(Terraria.Program.SavePath).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase),"only the isolated test .plr may be released");
            File.Delete(__0);
            return false;
        }

        private static void CheckMoves(object context,object host,PlayerFileData active,object prior,object[] receipts,
            Action<PlayerFileData,bool> expect)
        {
            var scope=new Harmony("JueMingR.Tests.MoveReceipts");
            var delete=AccessTools.Method(typeof(Terraria.Utilities.FileUtilities),"Delete");
            scope.Patch(delete,prefix:new HarmonyMethod(typeof(NativeRecoveryFaultChecks),nameof(NoRecycleBin)));
            try
            {
                foreach(bool fromCloud in new[]{true,false})
                foreach(bool pending in new[]{false,true})
                {
                    var memory=new NativePlayerRenameChecks.MemoryCloud{EnabledByDefault=fromCloud};
                    SocialAPI.Cloud=memory;
                    string name="A_B"+(fromCloud?"C":"L")+(pending?"H":"N");
                    var source=PlayerFileData.CreateAndSave(new Player{name=name});
                    string from=source.Path;
                    string to=Main.GetPlayerPathFromName(name.Replace('_','.'),!fromCloud);
                    var obsolete=new PlayerFileData(to,!fromCloud){Player=new Player{name=name.Replace('_','.')}};
                    obsolete.SetPlayTime(TimeSpan.FromHours(6));
                    expect(obsolete,false);
                    foreach(var r in receipts)Call(r,"Remember");
                    expect(source,false);
                    if(pending)foreach(var r in receipts)Call(r,"Remember");
                    if(fromCloud)source.MoveToCloud();
                    else
                    {
                        syntheticSource=from;
                        memory.Mode=1;source.MoveToCloud();memory.Mode=0;
                    }
                    Require(source.Path==from && source.IsCloudSave==fromCloud,"no-op or rejected move");
                    expect(source,pending);expect(obsolete,true);
                    // Simulate the provider retaining a successfully copied source.
                    if(fromCloud && pending)memory.Mode=4;
                    if(fromCloud)source.MoveToLocal();else source.MoveToCloud();
                    Require(source.Path==to && source.IsCloudSave!=fromCloud,"native file switch reaches the reused target");
                    var moved=Player.LoadPlayer(to,!fromCloud);
                    Require(moved.Player.name==name,"moved native player loads");
                    expect(moved,pending);
                    if(fromCloud && pending)expect(Player.LoadPlayer(from,true),true);
                    if(!pending && fromCloud)CheckNewServiceUser(context,host,moved,active,prior);
                    Console.WriteLine("PASS native service move fromCloud="+fromCloud+" pending="+pending);
                }
            }
            finally {syntheticSource=null;scope.Unpatch(delete,HarmonyPatchType.All,scope.Id);}
        }
        private static void CheckNewServiceUser(object context,object host,PlayerFileData loaded,PlayerFileData active,object prior)
        {
            // The receipt check alone cannot prove the actual service owners
            // dropped the old session's cached need and dialog state.
            var old=Main.LocalPlayer;
            var p=loaded.Player;
            var input=Get(context,"Input");
            var settings=(RecoverySettings)Get(host,"Services");
            var achievements=typeof(Main).GetField("_achievements",Flags);
            var empty=achievements.GetValue(Main.instance);
            void Activate(PlayerFileData file,Player body)
            {
                Main.ActivePlayerFileData=file;Main.player[Main.myPlayer]=body;
                Call(context,"UpdateRuntime");
                NativeQuickItemChecks.Sample(input,new Microsoft.Xna.Framework.Input.Keys[0]);
                NativeQuickItemChecks.Sample(input,new Microsoft.Xna.Framework.Input.Keys[0]);
                Call(Get(context,"nativeNpcs"),"BeginTick");
            }
            try
            {
                achievements.SetValue(Main.instance,prior);
                p.whoAmI=Main.myPlayer;p.active=true;p.position=old.position;p.chest=-1;p.SetTalkNPC(-1);
                p.statLifeMax2=500;p.statLife=400;p.mouseInterface=false;
                p.bank4.item[0]=NativeCoinChecks.Coin(73,1);
                Activate(loaded,p);
                NativeRecoveryChecks.Save(settings,new RecoveryOptions(nurse:true));
                long before=NativeRecoveryServiceChecks.Total(p);
                NativeRecoveryChecks.Frame(host,input,3500);
                long paid=NativeRecoveryServiceChecks.Total(p);
                Require(p.statLife==500 && paid<before && p.talkNPC==-1,"new file owner gets actual paid nurse service");
                NativeRecoveryChecks.Save(settings,new RecoveryOptions(tax:true));
                p.taxMoney=12345;
                long coins=NativeRecoveryServiceChecks.WorldCoins();
                NativeRecoveryChecks.Frame(host,input,3600);
                long after=NativeRecoveryServiceChecks.WorldCoins();
                Require(after>coins && p.taxMoney==0 && NativeRecoveryServiceChecks.Total(p)==paid && p.talkNPC==-1,
                    "new file owner receives actual tax world drop without direct credit");
                NativeRecoveryChecks.Frame(host,input,3700);
                Require(after==NativeRecoveryServiceChecks.WorldCoins(),"no repeat collection");
            }
            finally
            {
                NativeRecoveryChecks.Save(settings,new RecoveryOptions());
                Activate(active,old);achievements.SetValue(Main.instance,empty);
            }
        }
        private static void Treated(){if(fault==6){fault=0;throw new InvalidOperationException("after-real-treatment");}}
        private static void Paid(bool __result){if(fault==3 && __result){fault=0;throw new InvalidOperationException("isolated fault after real payment");}}
        private static void Requested(){if(fault==4){fault=0;throw new InvalidOperationException("isolated fault after real world request");}}
        private static void Portrait(){if(fault==5 && Main.LocalPlayer.taxMoney==0 && Main.LocalPlayer.talkNPC==1){fault=0;throw new InvalidOperationException("isolated fault after real settlement");}}
    }
}
