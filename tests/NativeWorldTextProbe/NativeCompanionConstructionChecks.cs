using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JueMingR.Features.Blueprint;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        // Real selection, activation, local order, native hand, world match
        // and ordinary profile outlet. No task registry or model fixture.
        private static void CompanionConstruction(object context, object host, object tools, object input)
        {
            var owner = Reset(context,host,tools,input);
            var crew = Get(context,"Companions");
            var profiles = Get(crew,"profiles");
            var map = (RedRegionMap)Get(host,"redMap");
            var zones = crew.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionZones",true);
            bool CanEdit() => (bool)AccessTools.Property(zones,"CanEdit").GetValue(null);
            bool Forbid(bool value) => (bool)AccessTools.Method(zones,"SetForbidBuild").Invoke(null,new object[] { value });
            var window = Get(Get(context,"Shell"),"CompanionUi");
            var screen = new Vector2(1280,900);
            var shell = Get(context,"Shell");
            var renderer = Get(shell,"renderer");
            Call(renderer,"RefreshResources");
            Call(renderer,"Prepare",Get(shell,"State"),screen.X,screen.Y,1f);
            void Layout() => Call(window,"PrepareLayout",Matrix.Identity,screen);
            object Control(string key)
            {
                var items = ((IEnumerable)Get(window,"controls")).Cast<object>();
                var found = items.SingleOrDefault(item=>((string)Get(item,"Key")).StartsWith(key + "/",StringComparison.Ordinal));
                Require(found != null, "missing " + key + " visible=" + Get(window,"Visible") + " page=" + Get(window,"page") +
                    " owner=" + owner.position + " count=" + Get(Get(window,"construction"),"Count") +
                    " controls="+string.Join(",",items.Select(row=>Get(row,"Key").ToString().Split('/')[0])));
                return found;
            }
            void Click(string key)
            {
                Layout();
                var point = NativeToolsUiChecks.Point(Get(Control(key),"Rect"));
                foreach (bool left in new[] { false,true,false })
                {
                    NativeToolsUiChecks.Mouse(point,left);
                    Call(window,"ProcessLayoutInput",true,new KeyboardState(),point,Matrix.Identity,screen,true,0);
                }
                Layout();
            }
            object Choice() { Layout(); return Get(window,"construction"); }
            object Submit(object choice) => Call(crew,"ChangeConstruction",choice);
            var nearby = Get(window,"nearbySites");
            var red = new RedRegionMap();
            var siteType = host.GetType().GetNestedType("CompanionSite",BindingFlags.NonPublic);
            object Site(RedRegion region) => Activator.CreateInstance(siteType,BindingFlags.Instance | BindingFlags.NonPublic,null,
                new object[] { host,null,region,0f },null);
            bool Near(object site,Rectangle bounds) => (bool)Call(site,"Near",bounds,48);
            red.Replace(Enumerable.Range(30,21).Select(y=>new BlueprintSpan(y,30,y==50?51:31)).ToArray());
            var elbow = Site(red.Regions.Single());
            Require(Near(elbow,new Rectangle(34*16,31*16,16,16)) && !Near(elbow,new Rectangle(34*16+1,31*16,16,16)) &&
                !Near(elbow,new Rectangle(43*16,36*16,16,32)), "exact three-tile inclusive radius excludes the L-shaped hole");
            Until(context,input,()=> (bool)Get(host,"RedSceneReady") && (bool)Get(profiles,"Ready") && CanEdit());
            var oldSpawn = new Point(Main.spawnTileX,Main.spawnTileY);
            var originalPosition = owner.position;
            Main.spawnTileX=40; Main.spawnTileY=41;
            Terraria.GameContent.Creative.CreativePowerManager.Initialize();
            new Harmony("JueMingR.Tests.QuickItemOutlets").Unpatch(AccessTools.Method(typeof(Player),"Spawn"),
                HarmonyPatchType.Prefix,"JueMingR.Tests.QuickItemOutlets");
            Guid Join(string name)
            {
                Require((bool)Call(crew,"Create",name),"create construction profile");
                var id = (Guid)Get(crew,"LastCreatedId");
                Until(context,input,()=> (bool)Call(profiles,"IsSaved",id));
                Require((bool)Call(crew,"Join",id),"join construction profile " + GetOptional(crew,"Feedback"));
                return id;
            }
            var first = Join("施工甲");
            var second = Join("施工乙");
            var body = (Player)Call(crew,"GetBody",first);
            var other = (Player)Call(crew,"GetBody",second);
            var actor = Call(crew,"Owned",body);
            var helper = Call(crew,"Owned",other);
            CompanionProfile Profile() => ((IEnumerable)Get(crew,"Profiles")).Cast<CompanionProfile>().Single(row => row.Id == first);
            void Open()
            {
                NativeToolsUiChecks.Mouse(Vector2.Zero,false);
                Call(window,"Toggle",Get(Get(Get(Get(context,"Shell"),"State"),"Layout"),"Viewport"));
                Call(window,"SelectProfile",first);
                Call(window,"SelectPage",4);
                Layout();
            }
            void Tick()
            {
                Step(context,input);
                body.Update(body.whoAmI);
                other.Update(other.whoAmI);
            }
            void Finish(string label)
            {
                for (int n=0;n<950 && GetOptional(actor,"TaskWork")!=null;n++) Tick();
                Require(GetOptional(actor,"TaskWork")==null && GetOptional(actor,"TaskWorldHand")==null &&
                    GetOptional(actor,"TaskTravel")==null && Profile().Behavior.Follow,label+" releases hand, navigation and resumes following");
            }
            try
            {
                for (int i=0;i<10;i++) Tick();
                var before = Profile().Behavior;
                before.Follow=false;
                Require((bool)Call(crew,"SetBehavior",first,before),"standby before the local dispatch");
                NativeToolsChecks.Tile(43,42,TileID.Stone);
                Main.tile[43,42].wire(true); Main.tile[43,42].actuator(true);
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>()); Call(host,"ToggleRed");
                Call(host,"AcceptRedPointer",true,false,43,42,200,160);
                Call(host,"AcceptRedPointer",false,true,43,42,200,160);
                Call(host,"CommitRed");
                var region = map.Regions.Single();
                Open();
                Require(!(bool)Get(Control("construction-start"),"Enabled"),"default world prohibition prevents a local start");
                Call(window,"Close");
                Require(Forbid(false),"explicit world authorization");
                Until(context,input,CanEdit);
                Open();
                var stale = Choice();
                int queries = (int)Get(nearby,"Queries");
                int layouts = (int)Get(window,"LayoutBuilds");
                for (int i=0;i<120;i++) Layout();
                Require((int)Get(nearby,"Queries")==queries && (int)Get(window,"LayoutBuilds")==layouts,
                    "stable action page reuses its actual nearby set and row");
                owner.position.X -= 100;
                Require(Submit(stale)!=null && GetOptional(actor,"TaskWork")==null,"moving the owner invalidates a pending start");
                owner.position = originalPosition;
                Click("construction-start");
                var stop = Choice();
                Require(GetOptional(actor,"TaskWork")!=null && !(bool)Call(crew,"SetManualFollow",Profile().OwnerId,first,true),
                    "local job reserves an independent actor without exposing a model command");
                Click("profile:"+second);
                Require((int)Get(Choice(),"Others")==1 && (bool)Get(Control("construction-start"),"Enabled"),
                    "another worker can join the same red component");
                Click("construction-start");
                Click("construction-stop");
                Click("profile:"+first);
                Click("construction-stop");
                Require(Profile().Behavior.Follow,"stopping restores follow even from standby");
                body.inventory[0].SetDefaults(ItemID.PlatinumPickaxe);
                other.inventory[8].SetDefaults(ItemID.WireCutter);
                foreach (var tool in other.inventory) if (tool.pick > 0) tool.TurnToAir();
                other.Bottom = owner.Bottom + new Vector2(18*16,0);
                other.velocity = Vector2.Zero;
                Click("construction-start");
                Require(Submit(stop)!=null && GetOptional(actor,"TaskWork")!=null,"the old stop cannot retire a later order");
                Click("profile:"+second);
                Click("construction-start");
                Require(GetOptional(helper,"TaskWork")!=null && Vector2.Distance(owner.Bottom,other.Bottom)<=32,
                    "one click recalls a distant helper through the ordinary native teleport before work");
                owner.position.X += 240;
                Require((Guid)Get(Choice(),"Job")!=Guid.Empty,"distance no longer gates the active order");
                Call(window,"Close");
                object Order(object worker) => Get(Get(Get(Get(worker,"TaskWork"),"Current"),"State"),"Order");
                var miner = Order(actor);
                var cutter = Order(helper);
                bool witnessedPick = false, witnessedCutter = false;
                for (int n=0;n<950 && (GetOptional(actor,"TaskWork")!=null || GetOptional(helper,"TaskWork")!=null);n++)
                {
                    long Reads(object order) => (long)(GetOptional(order,"Inspected") ?? 0L);
                    long firstReads = Reads(miner), secondReads = Reads(cutter);
                    Tick();
                    Require(Reads(miner)-firstReads<=96 && Reads(cutter)-secondReads<=96, "bounded red planning per worker");
                    var a = GetOptional(actor,"TaskWorldHand");
                    var b = GetOptional(helper,"TaskWorldHand");
                    Require(a==null || b==null,"only one active hand may claim this cell");
                    if (a!=null) witnessedPick |= (string)Get(a,"Operation")=="mine";
                    if (b!=null) witnessedCutter |= (string)Get(b,"Operation")=="cut_wire";
                    if (GetOptional(actor,"TaskWork")!=null) Require(body.Center.X < owner.Center.X - 96, "miner stays at the site");
                    if (GetOptional(helper,"TaskWork")!=null) Require(other.Center.X < owner.Center.X - 96, "recalled helper stays at the site");
                }
                Require(witnessedPick && witnessedCutter && GetOptional(helper,"TaskWork")==null && GetOptional(helper,"TaskWorldHand")==null &&
                    ((IEnumerable)Get(crew,"Profiles")).Cast<CompanionProfile>().Single(row=>row.Id==second).Behavior.Follow,
                    "each worker used its own tool before following again, pick="+witnessedPick+" cutter="+witnessedCutter);
                Finish("red");
                Require(!Main.tile[43,42].active() && !Main.tile[43,42].wire() && !Main.tile[43,42].actuator() &&
                    (bool)Call(host,"RedCompleted",region),"native companion pick and cutter finish the entire red area after closing");
                owner.position = originalPosition;
                body.Bottom = other.Bottom = owner.Bottom;
                body.velocity = other.velocity = Vector2.Zero;
                // The miner can legitimately pick up the previous stone.
                // Keep a single known source for the blue debit assertion.
                foreach (var piece in body.inventory) if (piece.type==ItemID.StoneBlock) piece.TurnToAir();
                body.inventory[9].SetDefaults(ItemID.StoneBlock); body.inventory[9].stack=3;
                Place(context,host,input,Asset(host,new CaptureCell { Layers=CaptureLayer.Tile, TileType=TileID.GoldBrick },
                    new CaptureCell { X=1, Layers=CaptureLayer.Tile, TileType=TileID.Stone }),42,42);
                Open();
                Click("construction-start");
                Click("profile:"+second);
                Require((int)Get(Choice(),"Others")==1 && !(bool)Get(Control("construction-start"),"Enabled"),
                    "a second worker cannot take an occupied blue placement");
                Call(window,"Close");
                Finish("blue");
                Require(!Main.tile[42,42].active() && Main.tile[43,42].active() && Main.tile[43,42].type==TileID.Stone &&
                    body.inventory[9].stack==2 && Scene(host).Length==1 && !(bool)Get(host,"AutoBuildEnabled") &&
                    !(bool)Get(host,"AutoDemolishEnabled"),"a missing first material yields to the next exact companion debit " +
                    $"first={Main.tile[42,42].active()} second={Main.tile[43,42].active()}/{Main.tile[43,42].type} remaining={body.inventory[9].stack} " +
                    $"scene={Scene(host).Length} owner={owner.Bottom} worker={body.Bottom} helper={other.Bottom}");
                Require(((IDictionary)Get(crew,"taskLedger")).Count==0,"ordinary dispatch added no historical chat job");
            }
            finally
            {
                Call(window,"Close");
                Call(crew,"Recall",first); Call(crew,"Recall",second);
                owner.position = originalPosition;
                Main.spawnTileX=oldSpawn.X; Main.spawnTileY=oldSpawn.Y;
                if (CanEdit()) Forbid(true);
                Call(host,"ClearProjection");
            }
        }
    }
}
