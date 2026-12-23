using System;
using JueMingR.Features.Blueprint;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Blueprint
{
    internal sealed partial class HostBlueprint
    {
        // Only a local delta gets an obligation. It outlives the hand but
        // never holds the work order, template, actor inventory or red map.
        private sealed class RemovalEvidence
        {
            internal readonly ushort Layer, BeforeType, BeforeWall;
            internal readonly int Actor;
            internal readonly bool Single;
            internal readonly object Socket;
            internal WeakReference<WorldItem> Birth;
            internal int Slot, Type;
            internal RemovalEvidence(DemolitionTarget target, Player p)
            {
                Layer=target.Layer; BeforeType=target.Before.Type; BeforeWall=target.Before.Wall;
                Actor=p.whoAmI; Single=target.Bounds.Width==1 && target.Bounds.Height==1;
                Socket=Netplay.Connection?.Socket;
            }
            internal bool Product(Item item)
            {
                if (!Single || item==null || item.IsAir) return false;
                if (Layer==TaskActuator) return item.type==ItemID.Actuator;
                if ((Layer&TaskWires)!=0) return item.type==ItemID.Wire;
                if (Layer==TaskWallBody) return item.createWall==BeforeWall;
                return BeforeType!=UInt16.MaxValue && item.createTile==BeforeType;
            }
        }

        private static ushort RemovalFields(ushort layer) => layer==TaskTileBody ? TaskTileFields :
            layer==TaskWallBody ? TaskWallFields : layer;

        internal TaskBuildPrediction BindDemolitionPrediction(DemolitionTarget target, Guid attempt, Player actor=null)
        {
            if (Main.netMode!=1) return null;
            return new TaskBuildPrediction { Owner=this,Removal=target,Body=actor??player,Attempt=attempt,
                Placement=target.Placement,Identity=target.Placement?.Identity,View=target.View,
                Target=target.Bounds,Bounds=target.Bounds,PlacementFields=target.Layer };
        }

        // The server forwards most 17 edits unchanged even if it refused
        // them. Only subtype 20 explicitly recomputes success from the tile.
        internal void ReceiveDemolitionEcho(byte operation, int x, int y, int fail)
        {
            if (operation!=20 || fail!=0 || !HasSession || !ReadTaskBuildDebt(x,y,out var debt) ||
                debt.Removal?.Layer!=TaskTileBody || (debt.Removal.BeforeType!=470 && debt.Removal.BeforeType!=475)) return;
            ConfirmRemoval(x,y,debt);
        }

        // Vanilla 1.4.6.2 assigns drops from a server-side tile operation
        // to the originating player. A new 21 at the exact cell centre plus
        // a subsequent 22 for that same object and actor is independent of
        // the initiating client's predicted edit. An update to an existing
        // item, an unreserved drop, or a different actor is not a receipt.
        internal void ObserveDemolitionDrop(int index, bool born)
        {
            if (!HasTaskBuildPredictions || !HasSession || (uint)index >= (uint)Main.maxItems) return;
            var item=Main.item[index];
            if (item==null || item.IsAir) return;
            var center=item.Center;
            int x=(int)(center.X/16),y=(int)(center.Y/16);
            if (center.X!=x*16+8 || center.Y!=y*16+8 || !ReadTaskBuildDebt(x,y,out var debt)) return;
            var proof=debt.Removal;
            if (proof==null || !ReferenceEquals(proof.Socket,Netplay.Connection?.Socket) || !proof.Product(item.inner)) return;
            if (born)
            {
                proof.Slot=index; proof.Type=item.type; proof.Birth=new WeakReference<WorldItem>(item);
                return;
            }
            if (proof.Birth==null || proof.Slot!=index || proof.Type!=item.type ||
                !proof.Birth.TryGetTarget(out var first) || !ReferenceEquals(first,item)) return;
            proof.Birth=null;
            if (item.playerIndexTheItemIsReservedFor==proof.Actor) ConfirmRemoval(x,y,debt);
        }

        private void ConfirmRemoval(int x,int y,TaskBuildDebt debt)
        {
            var proof=debt.Removal;
            if (proof==null || !TerrainKnown(x,y) || !ReferenceEquals(proof.Socket,Netplay.Connection?.Socket) ||
                (DemolitionLayers(Main.tile[x,y]) & proof.Layer)!=0) return;
            int region=TaskBuildRegion(x,y), key=TaskBuildCell(x,y);
            var cells=taskBuildDebts[region];
            debt.Fields&=(ushort)~RemovalFields(proof.Layer);
            debt.Removal=null;
            if (debt.Fields==0) cells.Remove(key); else cells[key]=debt;
            if (cells.Count==0) taskBuildDebts.Remove(region);
            InvalidateTaskBuildProof(new BlueprintProjectionBounds(x,y,1,1),proof.Layer);
        }
    }
}
