using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Terraria;
using Terraria.GameContent;
using Terraria.UI;

namespace JueMingR.TerrariaHost.Items
{
    internal static partial class ItemRetryWrites
    {
        private static void InstallReplacements(Harmony harmony)
        {
            var type=typeof(ItemRetryWrites);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemSlot),"EquipSwap"),
                prefix:new HarmonyMethod(type,nameof(WatchEquip)), finalizer:new HarmonyMethod(type,nameof(Equipped)));
            var drop=new HarmonyMethod(type,nameof(DropSource));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Player),"DropSelectedItem",
                new[]{typeof(int),typeof(Item).MakeByRefType()}),transpiler:drop);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Player),"GetOrDropItem"),transpiler:drop);
            var merge=new HarmonyMethod(type,nameof(WorldMerge));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(WorldItem),"TryCombiningIntoNearbyItems"),transpiler:merge);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(EmergencyStacking),"DoTransfer"),transpiler:merge);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Player),"TryPurchasing"),
                transpiler:new HarmonyMethod(type,nameof(Purchase)));
        }

        private static void WatchEquip(Item[] __1,int __2,out Item __state)
        {
            var world=ItemPendingGuards.RetryWorld;
            __state=world!=null && ReferenceEquals(world.SessionPlayer.miscEquips,__1)?__1[__2]:null;
        }

        private static Exception Equipped(Item __0,Item[] __1,int __2,Item __result,Item __state,Exception __exception)
        {
            if(__state==null || ReferenceEquals(__state,__1[__2]))return __exception;
            // The equipment store precedes sound. A throwing tail can leave
            // the backpack original in place, with no return value delivered.
            var world=ItemPendingGuards.RetryWorld;
            world?.Transfer(__0,__1[__2]);
            if(__exception==null)world?.Transfer(__state,__result);
            return __exception;
        }

        // Use the native creation callback for this one request. Neither
        // the pool index nor ownership on a server echo identifies a donor.
        private static Item.NewItemModifier ObserveDrop(Item.NewItemModifier prior,Item source,Player owner)
        {
            if(Main.netMode!=0)return prior;
            var world=ItemPendingGuards.RetryWorld;
            if(world==null || !ReferenceEquals(owner,world.SessionPlayer))return prior;
            source=CursorOrigin(owner,source);
            if(!world.Held(source))return prior;
            return prior + TraceDrop(world,source);
        }

        // Keep closure allocation off both the clean and unrelated paths.
        private static Item.NewItemModifier TraceDrop(ItemHostObservation world,Item source)
        { return created=>world.Transfer(source,created.inner); }

        // A favorited cursor drop gives the actual slot-58 clone to GetItem
        // first. That object can enter an empty cell directly, feed multiple
        // stacks or leave a remainder for RequestNewItem. Hand off at this
        // call only; copying the cursor for display grants no such identity.
        private static void ReturnFavorite(Player owner,int slot,Item item)
        {
            if(slot!=58)return;
            var world=ItemPendingGuards.RetryWorld;
            if(world==null || !ReferenceEquals(owner,world.SessionPlayer))return;
            var origin=CursorOrigin(owner,item);
            if(!ReferenceEquals(origin,item))world.Transfer(origin,item);
        }

        private static IEnumerable<CodeInstruction> DropSource(IEnumerable<CodeInstruction> instructions,
            ILGenerator generator, MethodBase original)
        {
            var request=AccessTools.Method(typeof(Item),nameof(Item.RequestNewItem));
            var get=AccessTools.Method(typeof(Player),nameof(Player.GetItem),new[]{typeof(Item),typeof(GetItemSettings)});
            LocalBuilder remainder=null;
            int sites=0,returns=0;
            bool selected=original.Name=="DropSelectedItem";
            foreach(var op in instructions)
            {
                if(op.Calls(get) && selected)
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldind_Ref);
                    yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(ReturnFavorite)));
                    returns++;
                }
                if(op.Calls(request))
                {
                    // Load by ref after the cursor/58 exchange, or take the
                    // actual GetItem remainder after any successful fills.
                    if(selected)
                    {
                        yield return new CodeInstruction(OpCodes.Ldarg_2);
                        yield return new CodeInstruction(OpCodes.Ldind_Ref);
                    }
                    else yield return new CodeInstruction(OpCodes.Ldloc,remainder??throw new InvalidOperationException("drop-remainder"));
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(ObserveDrop)));
                    sites++;
                }
                yield return op;
                if(op.Calls(get) && !selected)
                {
                    remainder=generator.DeclareLocal(typeof(Item));
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Stloc,remainder);
                }
            }
            if(sites!=1 || selected && returns!=1)throw new InvalidOperationException("drop-request");
        }

        private static void Combined(WorldItem from,WorldItem to)
        {
            Handoff(ItemPendingGuards.RetryWorld,from.inner,to.inner);
        }

        // Both native world writers subtract then add the same positive
        // amount, before retiring a depleted donor. No pool walk or per-tick
        // snapshot, including when some unrelated stack remains disputed.
        private static IEnumerable<CodeInstruction> WorldMerge(IEnumerable<CodeInstruction> instructions,ILGenerator generator)
        {
            var code=instructions.ToList();
            var setter=AccessTools.PropertySetter(typeof(WorldItem),nameof(WorldItem.stack));
            var amount=generator.DeclareLocal(typeof(int));
            var from=generator.DeclareLocal(typeof(WorldItem));
            var to=generator.DeclareLocal(typeof(WorldItem));
            var subtract=code.FindIndex(i=>i.Calls(setter));
            var add=code.FindLastIndex(i=>i.Calls(setter));
            if(subtract<2 || add<=subtract || code.Count(i=>i.Calls(setter))!=2 ||
                code[subtract-1].opcode!=OpCodes.Sub || code[add-1].opcode!=OpCodes.Add ||
                !code[subtract-2].IsLdloc() || code[subtract-2].opcode!=code[add-2].opcode ||
                !Equals(code[subtract-2].operand,code[add-2].operand))throw new InvalidOperationException("world-stack");
            code.InsertRange(add+1,new[]{new CodeInstruction(OpCodes.Ldloc,from),new CodeInstruction(OpCodes.Ldloc,to),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(Combined)))});
            CaptureStore(code,add,amount,to);
            CaptureStore(code,subtract,amount,from);
            return code;
        }

        private static Item PaymentCopy(Item from,Item copy)
        {
            // Backups are private to TryPurchasing. A veto reaches the bag
            // through them only if native rollback actually writes a copy.
            if(!copy.IsAir)Moved(from,copy);
            return copy;
        }

        private static void PaymentExhausted(Item item)
        {
            if(item.IsAir)ItemPendingGuards.RetryWorld?.Held(item);
        }

        // The first SetDefaults(0) spends a stack outright. Each of the
        // other two break-coin branches writes --source.stack, optionally
        // clears that object, then credits the selected empty with 100.
        // Read those actual writers, not an allocation of the net wallet delta.
        private static IEnumerable<CodeInstruction> Purchase(IEnumerable<CodeInstruction> instructions,ILGenerator generator)
        {
            var code=instructions.ToList();
            var clone=AccessTools.Method(typeof(Item),"Clone",Type.EmptyTypes);
            var stack=AccessTools.Field(typeof(Item),"stack");
            var donor=generator.DeclareLocal(typeof(Item));
            var change=generator.DeclareLocal(typeof(Item));
            var amount=generator.DeclareLocal(typeof(int));
            var retire=AccessTools.Method(typeof(ItemRetryWrites),nameof(PaymentExhausted));
            int clear=0,copies=0,charges=0,credits=0;
            for(int i=0;i<code.Count;i++)
            {
                if(code[i].Calls(clone))
                {
                    code.Insert(i,new CodeInstruction(OpCodes.Dup));
                    code.Insert(i+2,new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(PaymentCopy))));
                    i+=2;copies++;
                }
                else if(code[i].operand is MethodInfo call && call.DeclaringType==typeof(Item) && call.Name=="SetDefaults" &&
                    code[i-1].opcode==OpCodes.Ldnull && code[i-2].LoadsConstant(0) && ++clear==1)
                {
                    code.Insert(i-2,new CodeInstruction(OpCodes.Dup));
                    code.Insert(i+2,new CodeInstruction(OpCodes.Call,retire));
                    i+=2;
                }
                else if(code[i].StoresField(stack))
                {
                    bool credit=code[i-1].LoadsConstant(100);
                    CaptureStore(code,i,amount,credit?change:donor);
                    i+=4;
                    if(!credit){charges++;continue;}
                    code.InsertRange(i+1,new[]{new CodeInstruction(OpCodes.Ldloc,donor),new CodeInstruction(OpCodes.Ldloc,change),
                        new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ItemRetryWrites),nameof(Moved))),
                        new CodeInstruction(OpCodes.Ldloc,donor),new CodeInstruction(OpCodes.Call,retire)});
                    i+=5;credits++;
                }
            }
            if(clear!=3 || copies!=4 || charges!=3 || credits!=2)
                throw new InvalidOperationException($"payment-stores {clear}/{copies}/{charges}/{credits}");
            return code;
        }
    }
}
