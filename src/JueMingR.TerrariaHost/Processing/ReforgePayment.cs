using System;
using JueMingR.TerrariaHost.Recovery;
using Terraria;

namespace JueMingR.TerrariaHost.Processing
{
    // Only reserve possible coin/change destinations against other operations.
    // No wallet estimate, inventory snapshot or post-payment recount.
    internal sealed class ReforgePayment
    {
        private readonly HostProcessing host;
        internal readonly ulong[] Slots=new ulong[5];
        internal ReforgePayment(HostProcessing host){this.host=host;}
        internal bool Capture(Player p)
        {
            Array.Clear(Slots,0,5);
            for(int a=0;a<5;a++)
            {
                var array=RecoverySource.AccountItems(p,a);
                for(int i=0;i<(a==0?54:40);i++)
                {
                    Item item=array[i];
                    if(item.IsAir || item.IsACoin){if(host.Items.Ownership.IsProtected(a,i) || host.Items.World.ManualMaterials.Contains(item) || a==0 && (i==host.Items.World.ManualSlot || p.inventoryChestStack[i]))return false;Slots[a]|=1UL<<i;}
                }
            }
            return true;
        }
    }
}
