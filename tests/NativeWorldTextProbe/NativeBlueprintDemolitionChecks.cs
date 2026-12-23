using System;
using JueMingR.Features.Blueprint;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        // This disposable world has an actual owner/world key. Use the
        // normal selection, ItemCheck and world-change reader throughout.
        private static void ConstructionDemolition(object context, object host, object tools, object input)
        {
            var p=Reset(context,host,tools,input);
            var map=(RedRegionMap)Get(host,"redMap");
            try
            {
                Until(context,input,()=> (bool)Get(host,"RedSceneReady"));
                Require(!(bool)Get(host,"AutoDemolishEnabled") && !(bool)Get(host,"RemoveConflictsEnabled"),
                    "both new switches default off");
                long idle=(long)Get(host,"RedVerificationReads"),search=(long)Get(host,"DemolitionSearchReads");
                for (int i=0;i<12;i++) Step(context,input);
                Require((long)Get(host,"RedVerificationReads")==idle && (long)Get(host,"DemolitionSearchReads")==search,
                    "empty scene has no clearance or tool search");
                p.inventory[12].SetDefaults(ItemID.PlatinumPickaxe);
                p.inventory[0].SetDefaults(ItemID.Gel);
                NativeToolsChecks.Tile(43,42,TileID.Dirt);
                NativeToolsChecks.Tile(44,42,TileID.Stone);
                Main.tile[44,42].wall=WallID.Wood;
                Main.tile[44,42].wire(true); Main.tile[44,42].wire4(true); Main.tile[44,42].actuator(true);
                Main.tile[43,42].liquid=16;
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>()); Call(host,"ToggleRed");
                Call(host,"AcceptRedPointer",true,false,43,42,200,160);
                Call(host,"AcceptRedPointer",false,true,44,42,200,160);
                Call(host,"CommitRed");
                Require(map.Regions.Count==1 && map.Regions[0].Area==2,"confirmed real red span");
                var region=map.Regions[0];
                for(int i=0;i<30;i++)Step(context,input);
                Require(Main.tile[43,42].active() && Main.tile[44,42].active() &&
                    (long)Get(host,"DemolitionSearchReads")==search && (long)Get(host,"RedVerificationReads")-idle==2,
                    "an idle nonempty red component verifies once, without choosing a tool, reads="+
                    ((long)Get(host,"RedVerificationReads")-idle)+" search="+((long)Get(host,"DemolitionSearchReads")-search)+
                    " active="+Main.tile[43,42].active()+"/"+Main.tile[44,42].active()+" ready="+Get(host,"RedSceneReady"));
                Call(host,"SetAutoDemolish",true);
                Until(context,input,()=> !Main.tile[43,42].active() && !Main.tile[44,42].active());
                Require(map.Current(region) && Main.tile[44,42].wall==WallID.Wood && Main.tile[44,42].actuator() &&
                    Main.tile[44,42].wire() && Main.tile[44,42].wire4(),"missing tools retain the same component");
                Require(WorldGen.PlaceTile(43,42,TileID.Sand,true,true),"new sand in a previously empty red cell");
                p.inventory[13].SetDefaults(ItemID.WireCutter); p.inventory[14].SetDefaults(ItemID.WoodenHammer);
                // Native timers count real Update steps. Sleeping between
                // hits would measure Windows timer granularity instead.
                int steps=0;
                while (steps<900 && (map.Regions.Count!=0 || (bool)Get(Get(tools,"Use"),"Active") || p.selectedItem!=0))
                { Step(context,input); steps++; }
                var t=Main.tile[44,42];
                Require(map.Regions.Count==0 && !(bool)Get(Get(tools,"Use"),"Active") && p.selectedItem==0,
                    $"red retirement after {steps} updates: wall={t.wall} actuator={t.actuator()} wire={t.wire()}/{t.wire4()} reads={Get(host,"RedVerificationReads")} regions={map.Regions.Count}");
                Require(!(bool)Get(host,"AutoBuildEnabled") && !Main.tile[43,42].active() && Main.tile[44,42].wall==0 &&
                    !Main.tile[44,42].actuator() && !Main.tile[44,42].wire4() && !Main.tile[44,42].wire() &&
                    (bool)Call(host,"RedCompleted",region) && p.inventory[0].type==ItemID.Gel,
                    "ordinary native tools cleared all non-liquid layers, retired the region and returned selection");
                Require(WorldGen.PlaceTile(43,42,TileID.Stone,true,true),"rebuild after red retirement");
                for (int i=0;i<90;i++) Step(context,input);
                Require(Main.tile[43,42].active(),"retired component cannot attack a new building");
                Call(host,"SetAutoDemolish",false);
                p=Reset(context,host,tools,input);
                Require(WorldGen.PlaceObject(44,42,TileID.Chairs,true),"original chair has a real two-member footprint");
                var cover=new CaptureCell { Layers=CaptureLayer.Wall,WallType=WallID.Wood };
                Place(context,host,input,Asset(host,cover),44,41);
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>()); Call(host,"ToggleRed");
                Call(host,"AcceptRedPointer",true,false,44,42,200,160);
                Call(host,"AcceptRedPointer",false,true,44,42,200,160);
                Call(host,"CommitRed");
                Require(map.At(44,42)!=null && map.At(44,41)==null,"red spans only touch the lower member");
                Call(host,"SetAutoDemolish",true);
                for (int i=0;i<100;i++) Step(context,input);
                Require(Main.tile[44,41].active() && Main.tile[44,42].active() && map.Regions.Count==1,
                    "a blue box touching the opposite member protects the whole chair");
                Call(host,"ClearProjection");
                Until(context,input,()=>map.Regions.Count==0 && !(bool)Get(Get(tools,"Use"),"Active"));
                Require(!Main.tile[44,41].active() && !Main.tile[44,42].active() && Main.tile[44,43].active(),
                    "ordinary partial overlap can remove the whole item without clearing other cells");
                Call(host,"SetAutoDemolish",false);
                p=Reset(context,host,tools,input);
                NativeToolsChecks.Tile(44,42,TileID.Dirt);
                var cell=new CaptureCell { Layers=CaptureLayer.Tile,TileType=TileID.Stone };
                Place(context,host,input,Asset(host,cell),44,42); SetAutomatic(host,input,true);
                for (int i=0;i<90;i++) Step(context,input);
                Require(Main.tile[44,42].active() && Main.tile[44,42].type==TileID.Dirt,"closed replacement switch preserves conflict");
                Call(host,"SetRemoveConflicts",true);
                Until(context,input,()=>!Main.tile[44,42].active());
                Require(Scene(host).Length==1,"without stone only the real obstruction is gone");
                p.inventory[12].SetDefaults(ItemID.StoneBlock); p.inventory[12].stack=3;
                Until(context,input,()=>Scene(host).Length==0);
                Require(Main.tile[44,42].active() && Main.tile[44,42].type==TileID.Stone && p.inventory[12].stack==2,
                    "resupply follows a fresh read and one real debit");
                NativeToolsChecks.Tile(45,42,TileID.Stone);
                cell.TilePaint=1; Place(context,host,input,Asset(host,cell),45,42);
                for (int i=0;i<100;i++) Step(context,input);
                Require(Scene(host).Length==1 && Main.tile[45,42].active() && p.inventory[12].stack==2,
                    "missing paint leaves the body intact and the projection incomplete");
            }
            finally
            {
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
                Call(host,"SetAutoDemolish",false); Call(host,"SetRemoveConflicts",false);
                Call(host,"SetAutoBuild",false); Call(host,"ClearProjection");
            }
        }
    }
}
