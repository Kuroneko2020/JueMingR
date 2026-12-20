using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JueMingR.Features.Items;
using JueMingR.Platform.Items;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.UI;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeInventoryStackingChecks
    {
        private static void CheckInterruptedRoutes(object context, object tools, object input, object items, object world, ItemOperationOwnership ownership)
        {
            CheckLucyTransfer(context,tools,input,items,ownership);
            CheckConfirmedSale(context,tools,input,items,world,ownership);
            var errors = new List<Exception>();
            foreach (var route in new[]{"hook","swap","ground","mixed","reverse","overflow","throw-key","death","cursor-use","soft-return",
                "favorite-stack","favorite-empty","favorite-partial","favorite-overflow"})
            {
                try { CheckInterruptedRoute(context,tools,input,items,world,ownership,route); }
                catch(Exception error) { Console.WriteLine("FAIL interrupted sale "+route+" "+error.Message); errors.Add(error); }
            }
            if (errors.Count!=0) throw new AggregateException("interrupted sale",errors);
        }

        private static Item clearedSource;
        private static void AfterClear(Item[] __0,int __2)
        {
            if(Main.cursorOverride!=10 || !ReferenceEquals(__0[__2],clearedSource) || !clearedSource.IsAir)return;
            interruptedSale=true;
            throw new InvalidOperationException("injected after actual item removal");
        }

        private static void CheckConfirmedSale(object context,object tools,object input,object items,object world,ItemOperationOwnership ownership)
        {
            var p=NativeToolExecutionChecks.Reset(context,tools,input,ItemID.CopperPickaxe,0,0);
            var patch=new Harmony("JueMingR.Tests.ClearedSale");
            var clear=AccessTools.Method(typeof(ItemSlot),"OverrideLeftClick",new[]{typeof(Item[]),typeof(int),typeof(int)});
            var port=(IItemOperationPort)Get(items,"Operations");
            ItemOperationState Sell()
            {
                Require(((IItemObservationSource)world).TryObserve(out var observation),"real pre-sale inventory");
                return port.Execute(new SellItemRequest(observation.Session,observation.ShopIdentity,observation.Slots[12])).State;
            }
            try
            {
                NativeProcessingFlowChecks.InitializeShop();
                Main.playerInventory=true;p.SetTalkNPC(0);Main.SetNPCShopIndex(1);
                for(int i=0;i<54;i++)p.inventory[i]=new Item(ItemID.StoneBlock);
                Item before=p.inventory[12]=new Item(ItemID.IronBar){stack=3};
                int Sold()=>Main.instance.shop[1].item.Take(39).Where(i=>i!=null && i.buyOnce && i.type==ItemID.IronBar).Sum(i=>i.stack);
                Require(Sell()==ItemOperationState.Rejected && !ReferenceEquals(p.inventory[12],before) &&
                    p.inventory[12].stack==3 && Sold()==0 && NativeReforgeChecks.Total(p)==0 && !ownership.SaleBlocked,
                    "native rollback rejection releases sale lease without credit or veto");
                p.inventory[52]=new Item();p.inventory[53]=new Item();
                clearedSource=p.inventory[12];interruptedSale=false;
                p.GetItemExpectedPrice(clearedSource,out long sell,out _);
                patch.Patch(clear,postfix:new HarmonyMethod(typeof(NativeInventoryStackingChecks),nameof(AfterClear)));
                var result=Sell();
                Require(result==ItemOperationState.Completed && interruptedSale && p.inventory[12].IsAir &&
                    NativeReforgeChecks.Total(p)==3*(sell/5) && Sold()==3 && !ownership.SaleBlocked,
                    $"after clear exception preserves exact verified credit and actual buyback result={result} fault={interruptedSale} air={p.inventory[12].IsAir} money={NativeReforgeChecks.Total(p)} sell={sell} stock={Sold()}");
                p.inventory[12]=new Item(ItemID.IronBar);
                Require(Sell()==ItemOperationState.Completed && Sold()==4 && NativeReforgeChecks.Total(p)==4*(sell/5),
                    "independent new goods still sell after completion");
            }
            finally
            {
                patch.Unpatch(clear,HarmonyPatchType.All,patch.Id);clearedSource=null;
                Main.SetNPCShopIndex(0);p.SetTalkNPC(-1);
            }
            Console.WriteLine("PASS real refusal, exception after source removal, independent normal sale");
        }

        private static void InterruptPopup(LucyAxeMessage.MessageSource __0)
        {
            if(__0!=LucyAxeMessage.MessageSource.Storage)return;
            interruptedSale=true;
            throw new InvalidOperationException("isolated Lucy popup failure");
        }

        private static void CheckLucyTransfer(object context,object tools,object input,object items,ItemOperationOwnership ownership)
        {
            var p=NativeToolExecutionChecks.Reset(context,tools,input,ItemID.CopperPickaxe,0,0);
            var transfer=AccessTools.Field(typeof(ItemSlot),"OnItemTransferred");
            var enter=AccessTools.Field(typeof(Player.Hooks),"OnEnterWorld");
            var previous=(Delegate)transfer.GetValue(null);
            var oldEnter=enter.GetValue(null);
            var cooldowns=(int[])AccessTools.Field(typeof(LucyAxeMessage),"_messageCooldownsByType").GetValue(null);
            var oldCooldowns=(int[])cooldowns.Clone();
            var patch=new Harmony("JueMingR.Tests.LucyPopup");
            var popup=AccessTools.Method(typeof(LucyAxeMessage),"SpawnPopupText");
            try
            {
                if(previous==null || !previous.GetInvocationList().Any(h=>h.Method.DeclaringType==typeof(LucyAxeMessage)))
                    LucyAxeMessage.Initialize();
                LucyAxeMessage.PutMessageTypeOnCooldown(LucyAxeMessage.MessageSource.Storage,0);
                NativeProcessingFlowChecks.InitializeShop();
                Main.playerInventory=true;p.SetTalkNPC(0);Main.SetNPCShopIndex(1);
                var axe=p.inventory[12]=new Item(5095);
                p.GetItemExpectedPrice(axe,out long sell,out _);
                long before=NativeReforgeChecks.Total(p);
                interruptedSale=false;
                patch.Patch(popup,prefix:new HarmonyMethod(typeof(NativeInventoryStackingChecks),nameof(InterruptPopup)));
                Configure(items,ItemAutomationSettings.Default.WithTypes(ItemListKind.Sell,new[]{5095}).WithEnabled(ItemActionKind.Sell,true));
                Call(context,"UpdateRuntime");
                Require(interruptedSale && sell>0 && NativeReforgeChecks.Total(p)==before+Math.Max(1,sell/5) &&
                    Main.instance.shop[1].item.Any(i=>i.type==5095 && i.buyOnce) && ReferenceEquals(axe,p.inventory[12]) &&
                    axe.type==5095 && !ownership.SaleBlocked,"real Lucy subscription enters Create after credit, injected popup fault before removal");
                Console.WriteLine("PASS Lucy 5095 actual storage subscription, injected popup interruption, real sale and buyback");
            }
            finally
            {
                patch.Unpatch(popup,HarmonyPatchType.All,patch.Id);
                transfer.SetValue(null,previous);enter.SetValue(null,oldEnter);
                Array.Copy(oldCooldowns,cooldowns,cooldowns.Length);
                Configure(items,ItemAutomationSettings.Default);
                Main.SetNPCShopIndex(0);p.SetTalkNPC(-1);
            }
        }

        private static int ReturnFavorite(object context,object input,Player p,object world,Item original,string route)
        {
            bool partial=route=="favorite-partial" || route=="favorite-overflow";
            bool overflow=route=="favorite-overflow";
            var guard=Get(world,"Interrupted");
            void Click(int slot,int cursor=0)
            {
                Main.cursorOverride=cursor;Main.mouseLeft=Main.mouseLeftRelease=true;
                try{ItemSlot.LeftClick(p.inventory,slot>=54?2:0,slot);}
                finally{Main.mouseLeft=false;Main.cursorOverride=0;}
            }
            Main.playerInventory=true;Main.mouseRight=false;
            p.controlThrow=false;p.noThrow=0;
            for(int i=1;i<49;i++)if(i!=12)p.inventory[i]=new Item(ItemID.StoneBlock);
            if(partial)p.inventory[10]=new Item(original.type){stack=original.maxStack-1};
            if(overflow)p.inventory[49]=new Item(ItemID.WoodenArrow);
            if(route=="favorite-stack")p.inventory[49]=new Item(original.type);
            // Exchange with a real ammo stack to leave only the intended
            // return cells free, including a genuinely full backpack.
            p.inventory[54]=new Item(ItemID.WoodenArrow);
            Click(12,3);Click(54);Click(12);
            Require(original.favorited && ReferenceEquals(Main.mouseItem,original) && p.inventory[12].type==ItemID.WoodenArrow,
                "native favorite and inventory swap leave the original on the cursor");
            Main.mouseRight=Main.mouseRightRelease=true;
            try
            {
                p.mouseInterface=true;
                p.dropItemCheck();
                Require(ReferenceEquals(Main.mouseItem,original) && !(bool)Call(guard,"Contains",p.inventory[58]),
                    "right click over UI leaves only an uncommitted mirror");
                p.mouseInterface=false;
                p.dropItemCheck();
            }
            finally{p.mouseInterface=false;Main.mouseRight=false;}
            Require(Main.mouseItem.IsAir && p.inventory[58].IsAir,"favorite was returned or dropped by vanilla");
            if(partial)Require(p.inventory[10].stack==original.maxStack,"one item merged before handling the remainder");
            if(overflow)
            {
                var drop=Main.item.Single(i=>i.type==original.type);
                Require(drop.stack==2,"only the remaining pair reached the world");
                for(int f=0;f<30 && (p.itemAnimation>0 || p.itemTime>0);f++)NativeToolsChecks.Frame(context,input);
                Click(49);Click(55);
                Require(p.inventory[49].IsAir && Main.mouseItem.IsAir,
                    $"manual ammo move made room for pickup old={p.inventory[49].type} cursor={Main.mouseItem.type} animation={p.itemAnimation}");
                drop.grabDelayTime=0;
                AccessTools.Method(typeof(Player),"PickupItem").Invoke(p,new object[]{drop});
                Require(drop.IsAir,"native pickup took the entire remainder");
            }
            else Require(!Main.item.Any(i=>i.type==original.type),"no item was thrown when the bag had room");
            int expected=partial?2:route=="favorite-stack"?4:3;
            Require(p.inventory[49].type==original.type && p.inventory[49].stack==expected,"actual return at 49 "+route);
            if(p.inventory[49].favorited)Click(49,3);
            if(partial && p.inventory[10].favorited)Click(10,3);
            Click(12);Click(54);
            Require(p.inventory[12].IsAir && Main.mouseItem.IsAir && !p.inventory[49].favorited &&
                (!partial || !p.inventory[10].favorited),"vanilla unfavorite and return of the independent ammo");
            p.inventory[12]=new Item(original.type);
            return expected;
        }

        private static void CheckInterruptedRoute(object context, object tools, object input, object items, object world,
            ItemOperationOwnership ownership, string route)
        {
            var p=NativeToolExecutionChecks.Reset(context,tools,input,ItemID.CopperPickaxe,0,0);
            var hook=route=="hook" || route=="swap";
            int type=hook?84:route=="cursor-use"?ItemID.HealingPotion:ItemID.IronBar;
            var oldEquip=p.miscEquips[4];
            int projectile=new Item(84).shoot;
            bool oldHook=Main.projHook[projectile];
            var previous=Main.item;
            bool right=Main.mouseRight, release=Main.mouseRightRelease, left=Main.mouseLeft, leftRelease=Main.mouseLeftRelease;
            var patch=new Harmony("JueMingR.Tests.SaleRoutes");
            var transfer=AccessTools.Method(typeof(ItemSlot),"AnnounceTransfer");
            try
            {
                var prototype=new Projectile();
                prototype.SetDefaults(projectile);
                Main.projHook[projectile]=prototype.aiStyle==7; // Main.Initialize in a headless fixture
                Configure(items,ItemAutomationSettings.Default);
                Main.item=Enumerable.Range(0,previous.Length).Select(i=>new WorldItem(new Item()){whoAmI=i}).ToArray();
                NativeProcessingFlowChecks.InitializeShop();
                p.SetTalkNPC(0); Main.playerInventory=true; Main.SetNPCShopIndex(1);
                Item original=p.inventory[12]=new Item(type){stack=hook?1:3};
                int quantity=original.stack;
                p.GetItemExpectedPrice(original,out long sell,out _);
                Require(sell>0 && Main.shopSellbackHelper.GetAmount(original)==0,"normal sell price and no previous buy "+route);
                long unit=Math.Max(1,sell/5);
                int Stock()=>Main.instance.shop[1].item.Take(39).Where(i=>i!=null && i.buyOnce && i.type==type).Sum(i=>i.stack);
                long before=NativeReforgeChecks.Total(p);
                var settings=ItemAutomationSettings.Default.WithTypes(ItemListKind.Sell,new[]{type}).WithEnabled(ItemActionKind.Sell,true);
                interruptedSale=false;
                patch.Patch(transfer,prefix:new HarmonyMethod(typeof(NativeInventoryStackingChecks),nameof(ThrowAfterCredit)));
                Configure(items,settings);
                try { Call(context,"UpdateRuntime"); }
                finally { patch.Unpatch(transfer,HarmonyPatchType.All,patch.Id); }
                long paid=NativeReforgeChecks.Total(p);
                Require(interruptedSale && paid==before+unit*quantity && ReferenceEquals(original,p.inventory[12]) &&
                    original.stack==quantity && Stock()==quantity && !ownership.SaleBlocked,
                    $"actual credit and shop before interruption {route} delta={paid-before} expected={unit*quantity} stock={Stock()}");
                Main.SetNPCShopIndex(0);p.SetTalkNPC(-1);
                Call(context,"UpdateRuntime");
                long reopenBalance=paid;
                int returned=0;
                if(route.StartsWith("favorite-",StringComparison.Ordinal))returned=ReturnFavorite(context,input,p,world,original,route);
                else if(route=="cursor-use" || route=="soft-return")
                {
                    Main.playerInventory=true;Main.mouseRight=false;
                    Main.mouseLeft=Main.mouseLeftRelease=true;
                    ItemSlot.LeftClick(p.inventory,0,12);
                    Main.mouseLeft=false;p.controlThrow=false;
                    p.dropItemCheck();
                    var guard=Get(world,"Interrupted");
                    Require(ReferenceEquals(Main.mouseItem,original) && !ReferenceEquals(original,p.inventory[58]) &&
                        !(bool)Call(guard,"Contains",p.inventory[58]),"pure mirror is not another disputed stack");
                    if(route=="cursor-use")
                    {
                        p.selectedItemState.Update();p.statLifeMax2=500;p.statLife=300;p.potionDelay=0;
                        p.controlUseItem=p.releaseUseItem=true;Main.mouseLeft=true;
                        try{p.ItemCheck();}
                        finally{p.controlUseItem=false;Main.mouseLeft=false;}
                        Require(p.selectedItem==58 && !ReferenceEquals(Main.mouseItem,original) && Main.mouseItem.stack==2 &&
                            p.statLife>300 && (bool)Call(guard,"Contains",Main.mouseItem),"actual potion use and returned cursor remainder");
                        p.selectedItemState.Select(0);
                        Main.playerInventory=false;
                        p.dropItemCheck();p.selectedItemState.Update();
                    }
                    else
                    {
                        int x=Main.spawnTileX,y=Main.spawnTileY;
                        try
                        {
                            Main.spawnTileX=Main.spawnTileY=40;
                            NativeBlueprintBuildChecks.LifecycleNativeDeath(p,()=>Require(p.dead,"softcore death"));
                            reopenBalance=NativeReforgeChecks.Total(p);
                        }
                        finally {Main.spawnTileX=x;Main.spawnTileY=y;}
                    }
                    int recipient=Array.FindIndex(p.inventory,i=>i.type==type);
                    Require(recipient>=0 && recipient<50 && Main.mouseItem.IsAir &&
                        p.inventory[recipient].stack==(route=="cursor-use"?2:3) && (bool)Call(guard,"Contains",p.inventory[recipient]),
                        "surviving cursor goods actually returned to inventory");
                    p.inventory[49]=p.inventory[recipient];
                    if(recipient!=49)p.inventory[recipient]=new Item();
                    p.inventory[12]=new Item(type);
                }
                else if(hook)
                {
                    var previousHook=p.miscEquips[4]=route=="swap"?new Item(type):new Item();
                    Main.mouseRight=Main.mouseRightRelease=true;
                    ItemSlot.RightClick(p.inventory,0,12);
                    Require(p.miscEquips[4].type==type && !ReferenceEquals(p.miscEquips[4],original) &&
                        !ReferenceEquals(p.miscEquips[4],previousHook) &&
                        p.inventory[12].IsAir==(route=="hook"),"right click actually equipped and returned the other endpoint");
                    Main.mouseRight=false;
                    Main.mouseLeft=Main.mouseLeftRelease=true;
                    ItemSlot.LeftClick(p.miscEquips,16,4);
                    Require(Main.mouseItem.type==type && p.miscEquips[4].IsAir,"remove real hook to cursor");
                    Main.mouseLeft=Main.mouseLeftRelease=true;
                    ItemSlot.LeftClick(p.inventory,0,13);
                    Require(Main.mouseItem.IsAir && p.inventory[13].type==type,"place old hook in inventory");
                    if(route=="hook") p.inventory[12]=new Item(type);
                }
                else
                {
                    if(route=="mixed") Main.item[0]=new WorldItem(new Item(type)){whoAmI=0,playerIndexTheItemIsReservedFor=p.whoAmI};
                    if(route=="overflow")
                    {
                        p.inventory[12]=new Item();
                        for(int i=1;i<50;i++) p.inventory[i]=new Item(ItemID.StoneBlock);
                        p.inventory[10]=new Item(type){stack=original.maxStack-1};
                        p.GetOrDropItem(original,GetItemSettings.ReturnItemFromSlot);
                        Require(p.inventory[10].stack==original.maxStack,"overflow filled one real partial stack");
                        p.inventory[49]=new Item();
                    }
                    else if(route=="death")
                    {
                        byte difficulty=p.difficulty;
                        int x=Main.spawnTileX,y=Main.spawnTileY;
                        try
                        {
                            p.difficulty=1;Main.spawnTileX=Main.spawnTileY=40;
                            NativeBlueprintBuildChecks.LifecycleNativeDeath(p,()=>Require(p.dead &&
                                Main.item.Any(i=>i.type==type && i.stack==3),"actual mediumcore death dropped three iron"));
                            Require(!p.dead && p.inventory[12].IsAir,"actual spawn without old goods");
                            reopenBalance=NativeReforgeChecks.Total(p);
                        }
                        finally {p.difficulty=difficulty;Main.spawnTileX=x;Main.spawnTileY=y;}
                    }
                    else if(route=="reverse" || route=="throw-key")
                    {
                        Main.mouseLeft=Main.mouseLeftRelease=true;
                        ItemSlot.LeftClick(p.inventory,0,12);
                        Main.mouseLeft=false;Main.playerInventory=false;
                        Require(ReferenceEquals(original,Main.mouseItem),"cursor owns the old iron");
                        if(route=="throw-key")
                        {
                            Main.playerInventory=true;Main.mouseRight=false;
                            p.controlThrow=p.releaseThrow=true;p.noThrow=0;
                            try{p.dropItemCheck();}
                            finally{p.controlThrow=false;}
                        }
                        else p.DropSelectedItem();
                        Require(Main.mouseItem.IsAir && p.inventory[58].IsAir,"drop exchanged cursor and 58");
                    }
                    else p.DropSelectedItem(12,ref p.inventory[12]);
                    var dropped=route=="death"?Main.item.Single(i=>i.type==type):Main.item[route=="mixed"?1:0];
                    Require(dropped.type==type && dropped.stack==(route=="overflow"?2:3),"actual physical drop");
                    if(route=="mixed")
                    {
                        var receiver=Main.item[0];receiver.position=dropped.position;
                        receiver.TryCombiningIntoNearbyItems();
                        Require(receiver.stack==4 && dropped.IsAir,"native world merge");
                        dropped=receiver;
                    }
                    if(route=="reverse")
                    {
                        var fresh=new WorldItem(new Item(type)){whoAmI=1,position=dropped.position,playerIndexTheItemIsReservedFor=p.whoAmI};
                        Main.item[1]=fresh;
                        dropped.TryCombiningIntoNearbyItems();
                        Require(fresh.IsAir && dropped.stack==4,"independent world item merged into the disputed receiver");
                    }
                    for(int i=1;i<10;i++)p.inventory[i]=new Item(ItemID.StoneBlock);
                    dropped.grabDelayTime=0;
                    AccessTools.Method(typeof(Player),"PickupItem").Invoke(p,new object[]{dropped});
                    int expected=route=="reverse" || route=="mixed"?4:route=="overflow"?2:3;
                    Require(p.inventory[49].type==type && p.inventory[49].stack==expected && dropped.IsAir,"actual native pickup to empty 49");
                    Require((bool)Call(Get(world,"Interrupted"),"Contains",p.inventory[49]),"the picked-up recipient carries this sale "+route);
                    p.inventory[12]=new Item(type);
                    if(route=="ground")
                    {
                        // Reuse the original pool slot and position. Keep the
                        // first catch out of the receiving inventory briefly.
                        Item oldIron=p.inventory[49];p.inventory[49]=new Item();
                        p.DropSelectedItem(12,ref p.inventory[12]);
                        var independent=Main.item[0];independent.grabDelayTime=0;
                        Require(independent.type==type && independent.stack==1,"same world pool slot reused for independent iron");
                        AccessTools.Method(typeof(Player),"PickupItem").Invoke(p,new object[]{independent});
                        Require(p.inventory[49].type==type && p.inventory[49].stack==1 && independent.IsAir,"real independent pickup");
                        p.inventory[12]=p.inventory[49];p.inventory[49]=oldIron;
                    }
                }
                Main.mouseRight=Main.mouseLeft=false;
                for(int i=0;i<45;i++) { NativeToolsChecks.Frame(context,input); }
                p.SetTalkNPC(0);Main.playerInventory=true;Main.SetNPCShopIndex(1);
                p.GetItemExpectedPrice(p.inventory[12],out long reopened,out _);
                Require(reopened>0 && Main.shopSellbackHelper.GetAmount(p.inventory[12])==0,"independent quote on shop re-entry "+route);
                unit=Math.Max(1,reopened/5);
                for(int i=0;i<45;i++)NativeToolsChecks.Frame(context,input);
                int old=hook?13:49;
                long delta=NativeReforgeChecks.Total(p)-reopenBalance;
                if(returned!=0)
                {
                    var guard=Get(world,"Interrupted");
                    Require(p.inventory[49].stack==returned && (bool)Call(guard,"Contains",p.inventory[49]) &&
                        (route!="favorite-partial" && route!="favorite-overflow" ||
                            p.inventory[10].stack==original.maxStack && (bool)Call(guard,"Contains",p.inventory[10])),
                        $"favorite recipient must retain the original quantity {route} delta={delta} stock={Stock()} old={p.inventory[49].stack} first={p.inventory[10].stack}");
                }
                Require(p.inventory[12].IsAir && p.inventory[old].type==type && delta==unit && Stock()==quantity+1 &&
                    (route!="overflow" || p.inventory[10].stack==original.maxStack),
                    $"only independent goods sell on reopening {route} delta={delta} unit={unit} stock={Stock()} old={p.inventory[old].stack} new={p.inventory[12].stack}");
                Console.WriteLine("PASS actual interrupted sale "+route+" credit="+(paid-before)+" independent="+delta);
            }
            finally
            {
                Main.mouseRight=right;Main.mouseRightRelease=release;Main.mouseItem=new Item();p.miscEquips[4]=oldEquip;
                Main.mouseLeft=left;Main.mouseLeftRelease=leftRelease;
                Main.projHook[projectile]=oldHook;
                Main.item=previous;Main.SetNPCShopIndex(0);p.SetTalkNPC(-1);
                Configure(items,ItemAutomationSettings.Default);
            }
        }
    }
}
