using System;
using System.Collections.Generic;
using Terraria;

namespace JueMingR.TerrariaHost.Items
{
    // One synchronous mutation, only while an affected quantity is present.
    // Preserve the old values across SetDefaults, TurnToAir and stack writes.
    // These observations never reserve inventory space or grant a new action.
    internal sealed class ItemRetryTransfer
    {
        private readonly struct Source
        {
            internal readonly Item Original;
            internal readonly int Type, Prefix, Stack;
            internal readonly bool Excluded, Held;
            internal Source(Item item, ItemHostObservation world)
            {
                Held=world==null || world.Held(item);
                Original=item; Type=item?.type??0; Prefix=item?.prefix??0; Stack=item?.stack??0;
                Excluded=item==null || item.IsAir || item.favorited || item.stack>=item.maxStack;
            }
            internal bool Coin => Type>=71 && Type<=74;
            internal bool Matches(Item item) => item!=null && item.type==Type && item.prefix==Prefix;
            internal int Remaining => Matches(Original)?Original.stack:0;
        }

        private readonly ItemHostObservation world;
        private readonly Player owner;
        private readonly long session;
        private readonly Item[] primary, other;
        private readonly Source[] before;
        private readonly int first, end;
        private readonly bool sort;
        private Item At(int index) => index<primary.Length?primary[index]:
            index<before.Length-1?other[index-primary.Length]:Main.mouseItem;

        internal ItemRetryTransfer(ItemHostObservation world,Item[] array,Item[] extra=null,bool sort=false)
        {
            this.world=world; owner=world.SessionPlayer;session=world.SessionGeneration;
            primary=array;other=ReferenceEquals(extra,array)?null:extra;this.sort=sort;
            first=ReferenceEquals(owner.inventory,array)?10:0;
            end=first==10?50:primary.Length;
            before=new Source[array.Length+(other?.Length??0)+1];
            for(int i=0;i<before.Length;i++)before[i]=new Source(At(i),world);
        }

        internal void Finish()
        {
            if(!ReferenceEquals(world.SessionPlayer,owner) || session!=world.SessionGeneration)return;
            bool coinTransfer=false;
            for(int i=0;i<before.Length;i++)
            {
                var from=before[i];
                if(!from.Held || from.Stack<=0 || from.Type<=0)continue;
                if(from.Coin){coinTransfer=true;continue;}
                if(sort && i>=first && i<end && !from.Excluded && !from.Coin && from.Original.ammo==0)
                {
                    FollowSort(before,first,i,from,world.Transfer);
                    continue;
                }
                // A cursor move or shift can replace the entire source with a
                // clone. Only actual gains of the moved kind inherit its veto.
                if(from.Remaining>=from.Stack && StillPresent(from.Original))continue;
                for(int j=0;j<before.Length;j++)
                {
                    Item target=At(j);
                    if(target==null || target.IsAir || !from.Matches(target))continue;
                    // Pure rearrangement of another stack is not a gain.
                    // Match its original reference even when sorting moved it.
                    if(!Gained(target))continue;
                    world.Transfer(from.Original,target);
                }
            }
            if(coinTransfer)
            {
                var transfer=new CoinChanges();
                for(int i=0;i<before.Length;i++)
                {
                    var source=before[i];
                    if(source.Coin)transfer.AddSource(source.Original,source.Type,source.Stack,source.Held);
                    transfer.AddTarget(At(i));
                }
                transfer.Finish(world.Transfer);
            }
            world.InvalidateObservation();
        }

        // A count normalization may rewrite every reference. Reserve unchanged
        // money first (including simple moves), then assign only net increases
        // to the remaining donors. Values are copper, so chained carries and
        // partial stacks do not spread a veto to unrelated denominations.
        internal sealed class CoinChanges
        {
            private sealed class Balance
            {
                internal readonly Item Item;
                internal readonly int Type;
                internal readonly bool Held;
                internal long Remaining;
                internal Balance(Item item,int type,int stack,bool held)
                {
                    Item=item;Type=type;Held=held;
                    Remaining=(long)stack*(type==71?1:type==72?100:type==73?10000:1000000);
                }
            }

            private readonly List<Balance> from=new List<Balance>(),to=new List<Balance>();
            internal void AddSource(Item item,int type,int stack,bool held=true)
            {
                if(stack>0)from.Add(new Balance(item,type,stack,held));
            }
            internal void AddTarget(Item item)
            {
                if(item!=null && !item.IsAir && item.IsACoin)to.Add(new Balance(item,item.type,item.stack,false));
            }
            internal void Finish(Action<Item,Item> transfer)
            {
                for(int pass=0;pass<4;pass++)
                    foreach(var input in from)
                    {
                        if(input.Remaining==0)continue;
                        foreach(var output in to)
                        {
                            if(output.Remaining==0 || pass<3 && input.Type!=output.Type ||
                                pass==0 && !ReferenceEquals(input.Item,output.Item) ||
                                pass==1 && input.Remaining!=output.Remaining)continue;
                            long amount=Math.Min(input.Remaining,output.Remaining);
                            input.Remaining-=amount;
                            output.Remaining-=amount;
                            if(input.Held)transfer(input.Item,output.Item);
                            if(input.Remaining==0)break;
                        }
                    }
            }
        }

        private bool Gained(Item target)
        {
            foreach(var prior in before)
                if(ReferenceEquals(prior.Original,target))
                    return !prior.Matches(target) || prior.Stack<target.stack;
            return true;
        }

        private bool StillPresent(Item item)
        {
            for(int i=0;i<before.Length;i++)if(ReferenceEquals(At(i),item))return true;
            return false;
        }

        // The companion window invokes the same native sort on a detached
        // projection. Return its edges only to the draft until actual Apply.
        internal sealed class SortProjection
        {
            private readonly Source[] sources;
            internal SortProjection(Item[] items,List<int> ignored)
            {
                sources=new Source[items.Length];
                for(int i=0;i<items.Length;i++)
                    if(!ignored.Contains(i))sources[i]=new Source(items[i],null);
            }
            internal void Finish(Action<Item,Item> transfer)
            {
                for(int i=0;i<sources.Length;i++)
                {
                    var source=sources[i];
                    if(source.Held && !source.Excluded)
                        FollowSort(sources,0,i,source,transfer);
                }
            }
        }

        // Native Sort fills earlier compatible partial stacks in original
        // order, excluding full/favorite stacks. Reordering moves references.
        // Intersect this source interval with actual final receiver counts in
        // that same order, including both sides of a partially emptied stack.
        private static void FollowSort(Source[] before,int first,int index,Source from,Action<Item,Item> transfer)
        {
            int start=0,offset=0;
            for(int i=first;i<index;i++)
                if(!before[i].Excluded && before[i].Type==from.Type && before[i].Prefix==from.Prefix)
                    start+=before[i].Stack;
            for(int i=first;i<=index;i++)
            {
                var to=before[i];
                if(to.Excluded || to.Type!=from.Type || to.Prefix!=from.Prefix || to.Remaining<=0)continue;
                if(offset<start+from.Stack && offset+to.Remaining>start)
                    transfer(from.Original,to.Original);
                offset+=to.Remaining;
            }
        }
    }
}
