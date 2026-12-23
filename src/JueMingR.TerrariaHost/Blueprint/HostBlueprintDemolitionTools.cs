using System;
using System.Collections.Generic;
using JueMingR.Features.Blueprint;
using JueMingR.TerrariaHost.Tools;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Blueprint
{
    internal sealed partial class HostBlueprint
    {
        private DemolitionTarget preparedRemoval, activeRemoval;
        private int removalSlot, redPoint, blueIndex, blueCell;
        private bool preferBlueRemoval, preferPlacement;
        private ulong nextRemovalSearch;
        private TaskProjectionRead removalRead;
        private BlueprintProjectionPlacement removalOwner;
        private BlueprintProjectionView removalView;
        private BlueprintProjectionBounds removalCore;
        private BlueprintProjectionWindow removalPage;
        private int removalX, removalY;
        private readonly Dictionary<BlueprintProjectionPlacement,(BlueprintProjectionView View,BlueprintProjectionBounds Core,BlueprintProjectionWindow Page)>
            removalPages=new Dictionary<BlueprintProjectionPlacement,(BlueprintProjectionView,BlueprintProjectionBounds,BlueprintProjectionWindow)>();
        private long removalRevision;

        internal bool PlayerWorkingOn(BlueprintProjectionBounds bounds) =>
            activeRemoval != null && MatchIntersects(activeRemoval.Bounds,bounds) ||
            activeBuild != null && MatchIntersects(activeBuild.Target.Bounds,bounds) ||
            HasSession && player.controlUseItem && bounds.Contains(Player.tileTargetX,Player.tileTargetY);

        private void ClearDemolitionSession()
        {
            ClearRedWatches(); ReleaseRemovalPage();
            activeRemoval=preparedRemoval=null;
            demolitionTiles=demolitionSections=demolitionSource=null;
            nextRemovalSearch=0; redPoint=blueIndex=0;
        }

        private bool CanRemoveAutomatically(Player p) => p != null && ReferenceEquals(p,player) && !p.noBuilding &&
            ControlsEnabled && !WorldActionsBlocked && !State.Active && !HasActiveCaptureWork && !ProjectionEditing &&
            pendingProjection == null && !deletePending && buildTools != null && !buildTools.ManualLeft &&
            buildTools.Admit(p,false) && !WorldGen.isGeneratingOrLoadingWorld;

        private static bool ToolReaches(Player p, Item tool, DemolitionTarget target) =>
            p.IsInTileInteractionRange(target.X,target.Y,TileReachCheckSettings.Simple,tool.tileBoost +
                (target.Operation == "cut_wire" ? p.blockRange : 0));

        private bool PrepareRemoval(Player p, DemolitionTarget target)
        {
            int best = -1, power = -1;
            for (int i=0;i<50;i++)
            {
                var item = p.inventory[i];
                if (!DemolitionTool(target,p,item) || !ToolReaches(p,item,target) || !buildTools.Candidate(p,i)) continue;
                int strength = target.Layer == TaskWallBody ? item.hammer : target.Layer != TaskTileBody ? 1 :
                    Main.tileAxe[target.Before.Type] ? item.axe : Main.tileHammer[target.Before.Type] ? item.hammer : item.pick;
                if (strength > power) { best=i; power=strength; }
            }
            if (best < 0) return false;
            preparedRemoval=target; removalSlot=best;
            return true;
        }

        private void AdvanceDemolition(ulong tick)
        {
            VerifyRedRegions(tick);
            bool red=AutoDemolishEnabled && RedSceneReady && RedRegions.Count!=0;
            bool blue=AutoBuildEnabled && RemoveConflictsEnabled && projectionScene.Count!=0;
            if (!blue || removalRevision!=projectionSceneRevision)
            {
                if (removalOwner!=null || removalPages.Count!=0) ReleaseRemovalPage();
                removalRevision=projectionSceneRevision;
            }
            var p=buildTools?.Player;
            if ((!red && !blue) || !CanRemoveAutomatically(p)) { preparedRemoval=null; return; }
            if (buildTools.Use.Active || tick<nextRemovalSearch) return;
            if (preparedRemoval!=null && RemovalEnabled(preparedRemoval) && DemolitionCurrent(preparedRemoval) &&
                DemolitionTool(preparedRemoval,p,p.inventory[removalSlot]) && ToolReaches(p,p.inventory[removalSlot],preparedRemoval) &&
                buildTools.Candidate(p,removalSlot)) return;
            preparedRemoval=null;
            int boost=0;
            for (int i=0;i<50;i++)
            {
                var item=p.inventory[i];
                if (item!=null && (item.pick>0 || item.axe>0 || item.hammer>0 || item.type==ItemID.WireCutter))
                    boost=Math.Max(boost,item.tileBoost+(item.type==ItemID.WireCutter ? p.blockRange : 0));
            }
            int rx=Player.tileRangeX+boost+2, ry=Player.tileRangeY+boost+3;
            var reach=new BlueprintProjectionBounds((int)(p.Center.X/16)-rx,(int)(p.Center.Y/16)-ry,2*rx+1,2*ry+1);
            if (preferBlueRemoval && blue) FindBlueRemoval(p,reach);
            if (preparedRemoval==null && red) FindRedRemoval(p,reach);
            if (preparedRemoval==null && !preferBlueRemoval && blue) FindBlueRemoval(p,reach);
            if (preparedRemoval==null) nextRemovalSearch=tick+3;
            else preferBlueRemoval=preparedRemoval.Region!=null;
        }

        // Cursor through the player's reach, never the world or a distant
        // component. A missing pick must not hide wires at the same location.
        private void FindRedRemoval(Player p, BlueprintProjectionBounds reach)
        {
            int count=reach.Width*reach.Height;
            for (int i=0;i<Math.Min(count,64);i++)
            {
                if (redPoint>=count) redPoint=0;
                int index=redPoint++, x=reach.Left+index%reach.Width, y=reach.Top+index/reach.Width;
#if DEBUG
                DemolitionSearchReads++;
#endif
                var region=redMap.At(x,y);
                if (region==null || !TerrainKnown(x,y) || DemolitionLayers(Main.tile[x,y])==0) continue;
                ushort skip=0;
                while (TryRedDemolition(region,x,y,skip,out var target))
                {
                    if (PrepareRemoval(p,target)) return;
                    skip |= target.Layer;
                }
            }
        }

        private void ReleaseRemovalPage(bool clear=true)
        {
            if (clear) removalPages.Clear();
            ReleaseTaskProjectionRead(removalRead);
            removalRead=null; removalOwner=null; removalView=null; removalPage=null; blueCell=0;
        }

        // The same immutable window transport as companion work. Even before
        // material inventory is published a true obstruction can be removed.
        // Four bounded immutable cores avoid reopening the library every
        // three ticks when a second placement exists. Neither world results
        // nor eligibility survive a pass.
        private void FindBlueRemoval(Player p, BlueprintProjectionBounds reach)
        {
            if (MaterialCatalog==null) return;
            if (removalOwner!=null && (!projectionScene.Contains(removalOwner) || !ReferenceEquals(removalOwner.View,removalView) ||
                removalOwner.OriginX!=removalX || removalOwner.OriginY!=removalY ||
                !MatchIntersects(reach,new BlueprintProjectionBounds(removalX+removalCore.Left,removalY+removalCore.Top,removalCore.Width,removalCore.Height))))
                ReleaseRemovalPage();

            if (removalOwner==null)
            {
                for (int n=0;n<Math.Min(projectionScene.Count,8);n++)
                {
                    if (blueIndex>=projectionScene.Count) blueIndex=0;
                    var owner=projectionScene[blueIndex++];
                    if (!owner.Positioned || !owner.Opened || owner.View==null || !TaskProjectionVersionCompatible(owner)) continue;
                    int left=Math.Max(0,reach.Left-owner.OriginX), top=Math.Max(0,reach.Top-owner.OriginY);
                    int right=Math.Min(owner.View.Width,reach.Right-owner.OriginX), bottom=Math.Min(owner.View.Height,reach.Bottom-owner.OriginY);
                    if (left>=right || top>=bottom) continue;
                    var core=new BlueprintProjectionBounds(left,top,right-left,bottom-top);
                    if (removalPages.TryGetValue(owner,out var retained) && ReferenceEquals(retained.View,owner.View) &&
                        retained.Core.Equals(core)) removalPage=retained.Page;
                    else
                    {
                        removalRead=BeginTaskProjectionRead(owner,owner.View.SourceBounds(core.Expand(18)));
                        if (removalRead==null) continue;
                    }
                    removalOwner=owner; removalView=owner.View; removalCore=core;
                    removalX=owner.OriginX; removalY=owner.OriginY;
                    break;
                }
            }
            if (removalOwner==null) return;
            if (removalRead!=null)
            {
                PollTaskProjectionRead(removalRead);
                if (removalRead.Error!=null) { ReleaseRemovalPage(); return; }
                if (removalRead.Window==null) return;
                if (!removalView.TryApplyWorkCore(removalRead.Window,removalCore,out removalPage,out _))
                { ReleaseRemovalPage(); return; }
                ReleaseTaskProjectionRead(removalRead); removalRead=null;
                if (removalPage.EstimatedBytes<=BuildSourceByteLimit/BuildSourcePartLimit &&
                    (removalPages.Count<BuildSourcePartLimit || removalPages.ContainsKey(removalOwner)))
                    removalPages[removalOwner]=(removalView,removalCore,removalPage);
            }
            for (int i=0;i<24 && blueCell<removalPage.Cells.Count;i++)
            {
                var cell=removalPage.Cells[blueCell++];
#if DEBUG
                DemolitionSearchReads++;
#endif
                if (!removalCore.Contains(cell.X,cell.Y) || !reach.Contains(cell.X+removalX,cell.Y+removalY)) continue;
                ushort skip=0;
                while (TryBlueDemolition(removalOwner,cell,removalPage.Objects,skip,out var target))
                {
                    if (PrepareRemoval(p,target)) return;
                    skip |= target.Layer;
                }
            }
            if (blueCell<removalPage.Cells.Count) return;
            ReleaseRemovalPage(false);
        }

        private bool RemovalEnabled(DemolitionTarget target) =>
            target.Region!=null ? AutoDemolishEnabled : AutoBuildEnabled && RemoveConflictsEnabled;

        private ToolIntent ChooseConstruction(Player p)
        {
            if (preferPlacement && preparedBuild!=null)
            {
                var normal=ChooseAutomaticBuild(p);
                if (normal!=null) { preferPlacement=false; return normal; }
            }
            var next=preparedRemoval;
            if (next==null || !CanRemoveAutomatically(p) || !buildTools.Candidate(p,removalSlot)) return ChooseAutomaticBuild(p);
            int slot=removalSlot; var tool=p.inventory[slot];
            bool Current() => RemovalEnabled(next) && CanRemoveAutomatically(p) && ReferenceEquals(p.inventory[slot],tool) &&
                DemolitionCurrent(next) && DemolitionTool(next,p,tool) && ToolReaches(p,tool,next);
            preparedRemoval=null;
            if (!Current()) return ChooseAutomaticBuild(p);
            var attempt=Guid.NewGuid();
            var prediction=BindDemolitionPrediction(next,attempt);
            bool submitted=false;
            // Switching back between single presses can outlast hitTile's
            // damage retention (notably a wooden hammer). Let vanilla hold
            // this point for several animations. A refused point still
            // yields the hand and cursor to the next candidate.
            int remaining=Math.Max(tool.useAnimation,tool.useTime)*6+1;
            void EndCheck()
            {
                if (prediction?.Before!=null) EndTaskBuildNative(prediction);
                if (!submitted || --remaining<=0 || !DemolitionCurrent(next)) buildTools.Use.Cancel();
            }
            return new ToolIntent
            {
                Kind=ToolKind.Build, Demolition=true, Slot=slot, MaximumConsumption=0, PreciseTarget=true,
                Target=new Vector2(next.X*16+8,next.Y*16+8),
                Valid=Current,
                Refresh=()=>remaining>0,
                TargetRejected=_=>buildTools.Use.Cancel(),
                Admitted=()=> { activeRemoval=next; preferPlacement=true; },
                ResolvedTarget=(x,y)=>x==next.X && y==next.Y,
                NativeBeginning=()=> { submitted=prediction==null || BeginTaskBuildNative(prediction,attempt); },
                NativeConsumer=(consumer,material,wall,animation)=>submitted &&
                    (consumer==ToolBuildConsumer.Mining && (next.Layer & 3)!=0 ||
                     consumer==ToolBuildConsumer.Cut && next.Layer==TaskTileBody ||
                     consumer==ToolBuildConsumer.HittingWall && next.Layer==TaskWallBody ||
                     consumer==ToolBuildConsumer.Wiring && next.Operation=="cut_wire"),
                NativeChecked=EndCheck,
                Completed=(started,unknown)=> { if (prediction?.Before!=null) EndTaskBuildNative(prediction); activeRemoval=null; }
            };
        }
    }
}
