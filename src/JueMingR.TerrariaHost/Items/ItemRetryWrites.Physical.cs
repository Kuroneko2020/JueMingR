using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.Tile_Entities;

namespace JueMingR.TerrariaHost.Items
{
    internal static partial class ItemRetryWrites
    {
        private static void InstallPhysicalTransfers(Harmony h)
        {
            var helper=typeof(ItemRetryWrites);
            h.Patch(AccessTools.DeclaredMethod(typeof(Player),"DoCoins"),transpiler:new HarmonyMethod(helper,nameof(Carry)));
            h.Patch(AccessTools.DeclaredMethod(typeof(Player),"SellItem"),transpiler:new HarmonyMethod(helper,nameof(SaleBackup)));
            h.Patch(AccessTools.DeclaredMethod(typeof(Player),"TryDroppingSingleItem",
                    new[]{typeof(IEntitySource),typeof(Item),typeof(int)}),
                transpiler:new HarmonyMethod(helper,nameof(DeathDrop)),postfix:new HarmonyMethod(helper,nameof(DeathSpent)));
            h.Patch(AccessTools.DeclaredMethod(typeof(Player),"DropItems"),prefix:new HarmonyMethod(helper,nameof(DeathCursor)));
            var copies=new HarmonyMethod(helper,nameof(CursorCopies));
            foreach(var name in new[]{"dropItemCheck","ItemCheck","PlaceWeapon","ItemCheck_TryPlacingWearablesOnMannequins","TileInteractionsUse"})
                h.Patch(AccessTools.DeclaredMethod(typeof(Player),name),transpiler:copies);
            foreach(var type in new[]{typeof(TEItemFrame),typeof(TEWeaponsRack),typeof(TEFoodPlatter),typeof(TEDeadCellsDisplayJar)})
                h.Patch(AccessTools.DeclaredMethod(type,type==typeof(TEDeadCellsDisplayJar)?"PlaceItemInJar":"PlaceItemInFrame"),transpiler:copies);
        }

        // 58 mirrors the cursor every update. It is not a second disputed
        // stack. Remember the exact pair weakly and use it only where vanilla
        // actually spends, returns or drops this mirror. No preview scan.
        private static readonly WeakReference<Item> mirror=new WeakReference<Item>(null);
        private static readonly WeakReference<Item> cursor=new WeakReference<Item>(null);

        private static Item CursorOrigin(Player p,Item item)
        {
            if(ReferenceEquals(p.inventory[58],item) && mirror.TryGetTarget(out var copy) && ReferenceEquals(copy,item) &&
                cursor.TryGetTarget(out var original) && ReferenceEquals(Main.mouseItem,original) &&
                item.type==original.type && item.prefix==original.prefix && item.stack<=original.stack)return original;
            return item;
        }

        private static Item RememberMirror(Item source,Item copy,Player p)
        {
            var world=ItemPendingGuards.RetryWorld;
            if(world!=null && ReferenceEquals(p,world.SessionPlayer) && !source.IsAir && world.Held(source))
            {mirror.SetTarget(copy);cursor.SetTarget(source);}
            return copy;
        }

        private static Item ReturnedCursor(Item source,Item copy,Player p)
        {
            var world=ItemPendingGuards.RetryWorld;
            if(world!=null && ReferenceEquals(p,world.SessionPlayer) && !copy.IsAir)
            {
                var from=CursorOrigin(p,source);
                world.Transfer(from,copy);
                if(!ReferenceEquals(source,from))cursor.SetTarget(copy);
            }
            return copy;
        }

        private static IEnumerable<CodeInstruction> CursorCopies(IEnumerable<CodeInstruction> instructions,MethodBase original)
        {
            var code=instructions.ToList();
            var clone=AccessTools.Method(typeof(Item),"Clone",Type.EmptyTypes);
            var mouse=AccessTools.Field(typeof(Main),"mouseItem");
            bool creating=original.Name=="dropItemCheck";
            int sites=0;
            for(int i=1;i<code.Count-1;i++)
            {
                if(!code[i].Calls(clone) || !(creating?code[i-1].LoadsField(mouse):code[i+1].StoresField(mouse)))continue;
                code.Insert(i,new CodeInstruction(OpCodes.Dup));
                code.Insert(i+2,new CodeInstruction(OpCodes.Ldarg_0));
                code.Insert(i+3,new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),
                    creating?nameof(RememberMirror):nameof(ReturnedCursor))));
                i+=3;sites++;
            }
            if(sites!=(original.Name=="ItemCheck_TryPlacingWearablesOnMannequins"?3:1))
                throw new InvalidOperationException("cursor-copies:"+original.Name);
            return code;
        }

        // Death takes 58 as its actual source. Softcore returns a surviving
        // stack through GetItem; mediumcore drops it before clearing the slot.
        private static void DeathCursor(Player __instance)
        {
            var world=ItemPendingGuards.RetryWorld;
            if(world==null || !ReferenceEquals(__instance,world.SessionPlayer))return;
            var item=__instance.inventory[58];
            var from=CursorOrigin(__instance,item);
            if(!ReferenceEquals(from,item))world.Transfer(from,item);
        }

        private static void DeathSpent(Player __instance,Item __1)
        {
            if(__1.IsAir && ReferenceEquals(__instance,ItemPendingGuards.RetryWorld?.SessionPlayer))
                ItemPendingGuards.RetryWorld.Held(__1);
        }

        private static IEnumerable<CodeInstruction> DeathDrop(IEnumerable<CodeInstruction> instructions)
        {
            int sites=0;
            foreach(var op in instructions)
            {
                if(op.operand is MethodInfo m && m.DeclaringType==typeof(Item) && m.Name=="NewItem" &&
                    m.GetParameters().Last().ParameterType==typeof(Item.NewItemModifier))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(ObserveDrop)));
                    sites++;
                }
                yield return op;
            }
            if(sites!=1)throw new InvalidOperationException("death-drop");
        }

        // Carry can run inside an automatic sale. Follow the actual increment
        // before recursion, then retire the spent reference before SellItem
        // refills it. Net wallet deltas cannot identify that second credit.
        private static void Carried(Player p,int slot,Item receiver)
        {
            var world=ItemPendingGuards.MoneyWorld(p);
            if(world!=null)Handoff(world,p.inventory[slot],receiver??p.inventory[slot]);
        }

        private static IEnumerable<CodeInstruction> Carry(IEnumerable<CodeInstruction> instructions,ILGenerator generator)
        {
            var code=instructions.ToList();
            var receiver=generator.DeclareLocal(typeof(Item));
            var amount=generator.DeclareLocal(typeof(int));
            var stack=AccessTools.Field(typeof(Item),"stack");
            var observe=AccessTools.Method(typeof(ItemRetryWrites),nameof(Carried));
            int writes=0,edges=0;
            for(int i=1;i<code.Count;i++)
            {
                if(code[i].StoresField(stack))
                {
                    if(code[i-1].opcode!=OpCodes.Add)throw new InvalidOperationException("carry-delta");
                    CaptureStore(code,i,amount,receiver);i+=4;writes++;
                }
                if(!(code[i].operand is MethodInfo call) || call.DeclaringType!=typeof(Item) ||
                    call.Name!="SetDefaults" && call.Name!="TurnToAir")continue;
                code.InsertRange(i+1,new[]{new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Ldarg_1),
                    call.Name=="SetDefaults"?new CodeInstruction(OpCodes.Ldnull):new CodeInstruction(OpCodes.Ldloc,receiver),
                    new CodeInstruction(OpCodes.Call,observe)});
                i+=4;edges++;
            }
            if(writes!=1 || edges!=2)throw new InvalidOperationException("carry-sites");
            return code;
        }

        private static Item BackedUp(Item source,Item copy,Player p)
        {
            if(copy.IsACoin)ItemPendingGuards.MoneyWorld(p)?.Transfer(source,copy);
            return copy;
        }

        // These 58 temporary clones become real inventory only on rejection.
        // Tracking a disputed coin here protects rollback even if the original
        // object has already been cleared and refilled by the same sale.
        private static IEnumerable<CodeInstruction> SaleBackup(IEnumerable<CodeInstruction> instructions)
        {
            int sites=0;
            var clone=AccessTools.Method(typeof(Item),"Clone",Type.EmptyTypes);
            foreach(var op in instructions)
            {
                if(!op.Calls(clone)){yield return op;continue;}
                yield return new CodeInstruction(OpCodes.Dup);
                yield return op;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(BackedUp)));
                sites++;
            }
            if(sites!=1)throw new InvalidOperationException("sale-backup");
        }
    }
}
