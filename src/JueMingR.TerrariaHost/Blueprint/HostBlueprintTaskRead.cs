using System;
using System.Collections.Generic;
using JueMingR.Features.Blueprint;
using JueMingR.TerrariaHost.ItemBrowser;
using Terraria;
using TileFact = JueMingR.TerrariaHost.Companions.HostCompanions.TileFact;

namespace JueMingR.TerrariaHost.Blueprint
{
    internal sealed partial class HostBlueprint
    {
        internal sealed class TaskProjectionRead
        {
            internal BlueprintProjectionIdentity Identity;
            internal BlueprintProjectionBounds Bounds;
            internal BlueprintProjectionWindow Window;
            internal bool Open, Requested;
            internal string Error;
        }

        private readonly Dictionary<BlueprintProjectionIdentity,TaskProjectionRead> taskProjectionReads =
            new Dictionary<BlueprintProjectionIdentity,TaskProjectionRead>();

        // The raw page contains no catalog qualification. Admission must use
        // the same capture/live version policy as the human build before
        // allocating work; it does not require the full Match to be ready.
        internal bool TaskProjectionVersionCompatible(BlueprintProjectionPlacement placement) =>
            BlueprintPlacementCatalog.CanReadVersion(placement.Summary.TargetVersion, NativeItemCatalog.PlacementTargetVersion);

        internal bool TaskProjectionHasKnownDifference(BlueprintProjectionPlacement placement)
        {
            var match = placement.Match;
            // The existing change observer invalidates these counts as soon
            // as a range changes. Task polling never scans the world again.
            return match != null && match.Current == match.Ranges.Length && match.Unknown == 0 &&
                ReferenceEquals(match.TargetView,placement.View) && match.OriginX == placement.OriginX &&
                match.OriginY == placement.OriginY && ProjectionQualificationCurrent(placement) &&
                placement.Qualification.EffectiveUnknownLayerCount == 0 &&
                match.Targets == placement.Qualification.EffectiveRequiredLayerCount && match.Matches < match.Targets;
        }

        internal TaskProjectionRead BeginTaskProjectionRead(BlueprintProjectionPlacement placement,BlueprintProjectionBounds bounds)
        {
            if (!HasSession || Library == null || !projectionScene.Contains(placement)) return null;
            var asset = placement.Identity;
            var identity = new BlueprintProjectionIdentity(asset.AssetId,asset.ContentRevision,asset.ContentHash,
                generation,++projectionGeneration);
            if (!Library.RequestProjectionOpen(identity)) return null;
            var read = new TaskProjectionRead { Identity = identity, Bounds = bounds };
            taskProjectionReads.Add(identity,read);
            return read;
        }

        internal void PollTaskProjectionRead(TaskProjectionRead read)
        {
            if (HasSession && read.Open && !read.Requested && read.Error == null && read.Window == null)
                read.Requested = Library.RequestProjectionWindow(read.Identity,1,read.Bounds);
        }

        internal void ReleaseTaskProjectionRead(TaskProjectionRead read)
        {
            if (read != null && taskProjectionReads.Remove(read.Identity)) Library?.ReleaseProjection(read.Identity);
        }

        private bool AcceptTaskProjectionRead(BlueprintProjectionReceipt receipt)
        {
            if (!taskProjectionReads.TryGetValue(receipt.Identity,out var read)) return false;
            switch (receipt.Kind)
            {
                case BlueprintProjectionReceiptKind.Opened: read.Open = true; break;
                case BlueprintProjectionReceiptKind.Window: read.Window = receipt.Window; break;
                case BlueprintProjectionReceiptKind.Failed: read.Error = receipt.Error ?? "未能读取蓝图区块。"; break;
            }
            return true;
        }

        // Only effects of admitted companion native uses are retained here,
        // not a second tile map. The short pre-call sample is dropped after
        // ItemCheck. A changed layer outlives the task/actor until the primary
        // decoder really transfers that layer or the native world is replaced.
        internal sealed class TaskBuildPrediction
        {
            internal HostBlueprint Owner;
            internal BlueprintProjectionPlacement Placement;
            internal BlueprintProjectionIdentity Identity;
            internal BlueprintProjectionView View;
            internal Guid Attempt;
            internal long WorldEpoch;
            internal int OriginX, OriginY, X, Y;
            internal BlueprintProjectionBounds Bounds;
            internal object Socket;
            internal TileFact[] Before;
            internal ushort[] Layers;
            internal int Changed;
            internal bool AwaitingAnchor, SeenAnchor, ObservedAuthority;
            internal int At(int x,int y) => (y-Bounds.Top)*Bounds.Width+x-Bounds.Left;
        }

        // Admission owns bounded live/uncertain operations, never expires an
        // old prediction to make room, and does not gate human construction
        // or non-blueprint world use. Stable OFF paths do not scan a list.
        private const int MaximumTaskBuildPredictions = 64;
        private readonly List<TaskBuildPrediction> taskBuildPredictions = new List<TaskBuildPrediction>();
        private Tile[,] taskBuildTiles;
        private object taskBuildWorld;
        private long taskBuildWorldEpoch;
        private bool TaskBuildWorldCurrent => ReferenceEquals(taskBuildTiles,Main.tile) && ReferenceEquals(taskBuildWorld,Main.ActiveWorldFileData);
        internal bool HasTaskBuildPredictions => taskBuildPredictions.Count != 0 && TaskBuildWorldCurrent;

        private void RecheckTaskBuildWorld()
        {
            // A menu, role swap or projection removal can keep this very
            // array. Release only on a true native world/array change.
            if(taskBuildTiles==null || TaskBuildWorldCurrent)return;
            taskBuildPredictions.Clear();taskBuildTiles=null;taskBuildWorld=null;taskBuildWorldEpoch++;
        }

        internal TaskBuildPrediction BindTaskBuildPrediction(BlueprintProjectionPlacement placement,BlueprintProjectionView view,
            int x,int y,BlueprintProjectionBounds footprint,Guid attempt)
        {
            return Main.netMode != 1 ? null : new TaskBuildPrediction { Owner=this,Placement=placement,Identity=placement.Identity,
                View=view,Attempt=attempt,OriginX=placement.OriginX,OriginY=placement.OriginY,X=x,Y=y,Bounds=footprint };
        }

        internal bool BeginTaskBuildNative(TaskBuildPrediction proof,Guid attempt)
        {
            var placement=proof.Placement;
            if (!HasSession || Main.netMode!=1 || placement==null || proof.Attempt!=attempt || proof.Identity.SessionGeneration!=generation ||
                !ReferenceEquals(placement.View,proof.View) || placement.OriginX!=proof.OriginX || placement.OriginY!=proof.OriginY ||
                !projectionScene.Contains(placement)) return false;
            RecheckTaskBuildWorld();
            if(taskBuildTiles==null) { taskBuildTiles=Main.tile;taskBuildWorld=Main.ActiveWorldFileData; }
            if (proof.Before!=null || proof.Changed!=0 || proof.AwaitingAnchor || proof.ObservedAuthority) return false;
            if (taskBuildPredictions.Count>=MaximumTaskBuildPredictions) return false;
            var bounds=proof.Bounds;
            if (bounds.Left<0 || bounds.Top<0 || bounds.Right>Main.maxTilesX || bounds.Bottom>Main.maxTilesY) return false;
            for(int i=0;i<taskBuildPredictions.Count;i++)
            {
                var old=taskBuildPredictions[i];
                if (!MatchIntersects(bounds,old.Bounds) || old.Changed==0 && old.Before==null) continue;
                // Another action cannot obtain a new before-image from this
                // same optimistic footprint, even after task replacement.
                for(int y=Math.Max(bounds.Top,old.Bounds.Top);y<Math.Min(bounds.Bottom,old.Bounds.Bottom);y++)
                    for(int x=Math.Max(bounds.Left,old.Bounds.Left);x<Math.Min(bounds.Right,old.Bounds.Right);x++)
                        if(old.Before!=null || old.Layers[old.At(x,y)]!=0) return false;
            }
            proof.Before=new TileFact[bounds.Width*bounds.Height];
            for(int y=bounds.Top;y<bounds.Bottom;y++) for(int x=bounds.Left;x<bounds.Right;x++)
                proof.Before[proof.At(x,y)]=ReadTaskBuildTile(x,y);
            proof.Socket=Netplay.Connection?.Socket; proof.WorldEpoch=taskBuildWorldEpoch;
            taskBuildPredictions.Add(proof);
            return true;
        }

        internal void EndTaskBuildNative(TaskBuildPrediction proof,bool sent,bool detach=false)
        {
            if (proof.Before!=null)
            {
                var before=proof.Before; proof.Before=null;
                if (proof.WorldEpoch==taskBuildWorldEpoch && TaskBuildWorldCurrent)
                {
                    var bounds=proof.Bounds;
                    ushort affected=0;
                    for(int y=bounds.Top;y<bounds.Bottom;y++) for(int x=bounds.Left;x<bounds.Right;x++)
                    {
                        int at=proof.At(x,y);
                        ushort layers=TaskBuildChangedLayers(before[at],ReadTaskBuildTile(x,y));
                        if(layers==0)continue;
                        if(proof.Layers==null)proof.Layers=new ushort[before.Length];
                        proof.Layers[at]=layers; proof.Changed++; affected|=layers;
                    }
                    InvalidateTaskBuildProof(bounds,affected);
                    proof.AwaitingAnchor=sent || proof.Changed!=0;
                }
            }
            if (detach) { proof.Placement=null;proof.View=null; }
            if (proof.Changed==0 && (!proof.AwaitingAnchor || detach)) taskBuildPredictions.Remove(proof);
        }

        private static TileFact ReadTaskBuildTile(int x,int y)
        { var tile=Main.tile[x,y]; return tile==null?default(TileFact):new TileFact(tile); }

        private static ushort TaskBuildChangedLayers(TileFact old,TileFact actual)
        {
            ushort bits=(ushort)((old.Wires^actual.Wires)<<4);
            if(old.Actuator!=actual.Actuator)bits|=8;
            if(old.Wall!=actual.Wall || actual.Wall!=0 && (old.WallPaint!=actual.WallPaint || old.WallCoating!=actual.WallCoating))bits|=2;
            if(old.Active!=actual.Active || actual.Active && (old.Type!=actual.Type || old.Inactive!=actual.Inactive || old.Slope!=actual.Slope ||
                old.Half!=actual.Half || old.Paint!=actual.Paint || old.TileCoating!=actual.TileCoating ||
                Main.tileFrameImportant[actual.Type] && (old.FrameX!=actual.FrameX || old.FrameY!=actual.FrameY)))bits|=1;
            return bits;
        }

        private ushort PendingTaskBuildLayers(int x,int y)
        {
            if(!HasTaskBuildPredictions)return 0;
            ushort result=0;
            for(int i=0;i<taskBuildPredictions.Count;i++)
            {
                var proof=taskBuildPredictions[i];
                if(proof.Bounds.Contains(x,y))
                {
                    if(proof.Before!=null)return 0xfb;
                    if(proof.Changed!=0)result|=proof.Layers[proof.At(x,y)];
                }
            }
            return result;
        }

        private bool TaskBuildNativeBlocksRetirement(BlueprintProjectionPlacement item)
        {
            if(!HasTaskBuildPredictions || item.Summary==null)return false;
            var bounds=new BlueprintProjectionBounds(item.OriginX,item.OriginY,item.Summary.Width,item.Summary.Height);
            for(int i=0;i<taskBuildPredictions.Count;i++)
                if(taskBuildPredictions[i].Before!=null && MatchIntersects(bounds,taskBuildPredictions[i].Bounds))return true;
            return false;
        }

        private void InvalidateTaskBuildProof(BlueprintProjectionBounds bounds,ushort layers)
        {
            // An identical authoritative value is still a new qualification.
            // Its decoder need not perform a changed-value store to wake Match.
            if(layers!=0)using(projectionChanges.BeginMutation(bounds,layers)) { }
        }

        internal void ReceiveTaskBuildImage(BlueprintProjectionBounds image,bool full,object primarySocket)
        {
            if(!HasSession || !HasTaskBuildPredictions || !ReferenceEquals(Netplay.Connection?.Socket,primarySocket))return;
            for(int i=taskBuildPredictions.Count-1;i>=0;i--)
            {
                var proof=taskBuildPredictions[i];
                if(proof.Before!=null || !MatchIntersects(image,proof.Bounds))continue;
                ushort restored=0;
                if(proof.Changed!=0)
                    for(int y=Math.Max(image.Top,proof.Bounds.Top);y<Math.Min(image.Bottom,proof.Bounds.Bottom);y++)
                        for(int x=Math.Max(image.Left,proof.Bounds.Left);x<Math.Min(image.Right,proof.Bounds.Right);x++)
                        {
                            int at=proof.At(x,y); ushort mask=proof.Layers[at];
                            if(mask==0)continue;
                            if(!full)
                            {
                                var tile=ReadTaskBuildTile(x,y);
                                // Packet 20 skips color writes when its paint
                                // bit is absent. A nonzero remaining paint
                                // might be local residue; 10 clears it first.
                                if(tile.Active && tile.Paint!=0)mask&=0xfe;
                                if(tile.Wall!=0 && tile.WallPaint!=0)mask&=0xfd;
                            }
                            proof.Layers[at]&=(ushort)~mask;restored|=mask;
                            if(proof.Layers[at]==0)proof.Changed--;
                        }
                InvalidateTaskBuildProof(proof.Bounds,restored);
                proof.SeenAnchor|=image.Contains(proof.X,proof.Y);
                if(proof.Changed!=0 || !proof.SeenAnchor && proof.Placement!=null)continue;
                proof.AwaitingAnchor=false;
                proof.ObservedAuthority=proof.Placement!=null && proof.Identity.SessionGeneration==generation && ReferenceEquals(proof.Socket,primarySocket);
                taskBuildPredictions.RemoveAt(i);
            }
        }
    }
}
