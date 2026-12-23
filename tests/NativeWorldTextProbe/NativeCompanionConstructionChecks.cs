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
            int demolitionHands = 0;
            object lastDemolitionHand = null;
            void Tick()
            {
                Step(context,input);
                var hand = GetOptional(actor,"TaskWorldHand");
                if (hand != null && hand != lastDemolitionHand && (string)Get(hand,"Operation") == "mine")
                { lastDemolitionHand = hand; demolitionHands++; }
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
                // Exercise real PickTile through the actor update. On grass
                // and moss a first strike can change type without clearing
                // the cell. Reacquire that cell under the same instruction.
                body.inventory[0].SetDefaults(ItemID.CopperPickaxe);
                void OrderPick(int type)
                {
                    NativeToolsChecks.Tile(43,42,type);
                    if (map.At(43,42)==null)
                    {
                        NativeQuickItemChecks.Sample(input,Array.Empty<Keys>()); Call(host,"ToggleRed");
                        Call(host,"AcceptRedPointer",true,false,43,42,200,160);
                        Call(host,"AcceptRedPointer",false,true,43,42,200,160);
                        Call(host,"CommitRed");
                    }
                    body.Bottom = other.Bottom = owner.Bottom;
                    body.velocity = other.velocity = Vector2.Zero;
                    Open(); Click("construction-start"); Call(window,"Close");
                    Require(GetOptional(actor,"TaskWork")!=null,"single-cell order admitted for "+type);
                }
                foreach (var cover in new[] { TileID.Grass, TileID.GreenMoss })
                {
                    int beforeHands = demolitionHands;
                    OrderPick(cover);
                    var target = map.At(43,42);
                    var cursor = Get(Get(Get(actor,"TaskWork"),"Current"),"State");
                    bool stripped = false;
                    for (int n=0;n<950 && GetOptional(actor,"TaskWork")!=null;n++)
                    {
                        Tick();
                        var current = Main.tile[43,42];
                        if (!current.active() || current.type!=(cover==TileID.Grass ? TileID.Dirt : TileID.Stone)) continue;
                        stripped = true;
                        Require(!(bool)Call(host,"RedCompleted",target) && (int)Get(cursor,"Moves")==0,
                            "the exposed substrate alone earns no removal");
                    }
                    Require(stripped && !Main.tile[43,42].active() && (bool)Call(host,"RedCompleted",target) &&
                        demolitionHands==beforeHands+2 && GetOptional(actor,"TaskWork")==null,
                        $"one dispatch strips and mines {cover}: stripped={stripped} active={Main.tile[43,42].active()} type={Main.tile[43,42].type} hands={demolitionHands-beforeHands}");
                }
                OrderPick(TileID.Grass);
                for (int n=0;n<120 && Main.tile[43,42].type==TileID.Grass;n++) Tick();
                Require(Main.tile[43,42].active() && Main.tile[43,42].type==TileID.Dirt && Forbid(true),
                    "revoke permission between stripping and excavation");
                Until(context,input,CanEdit);
                for (int n=0;n<240 && (GetOptional(actor,"TaskWork")!=null || GetOptional(actor,"TaskWorldHand")!=null);n++) Tick();
                Require(GetOptional(actor,"TaskWork")==null && GetOptional(actor,"TaskWorldHand")==null &&
                    Main.tile[43,42].active() && Main.tile[43,42].type==TileID.Dirt && Forbid(false),
                    "the stripped substrate still needs current build permission");
                Until(context,input,CanEdit);
                OrderPick(TileID.Stone);
                for (int n=0;n<120;n++)
                {
                    Tick();
                    if (GetOptional(actor,"TaskWorldHand") is object swing && (bool)Get(swing,"Submitted")) break;
                }
                Require(Main.tile[43,42].active() && GetOptional(actor,"TaskWorldHand")!=null,
                    "ordinary rock survives a first native strike");
                Main.tile[43,42].type=TileID.Dirt;
                Finish("foreign change");
                Require(Main.tile[43,42].active() && Main.tile[43,42].type==TileID.Dirt,
                    "an unrelated body change during animation does not count as a pick transformation");
                OrderPick(TileID.Dirt);
                Finish("fresh dirt order");
                Require(!Main.tile[43,42].active(),"a new instruction can still clear the authorised cell");
                Console.WriteLine("PASS companion native pick strips grass and moss then clears substrate; revoked and foreign changes remain");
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
                Call(host,"ClearProjection");
                void Dispatch(string label)
                {
                    body.Bottom = other.Bottom = owner.Bottom;
                    body.velocity = other.velocity = Vector2.Zero;
                    Open();
                    Click("construction-start");
                    Require(GetOptional(actor,"TaskWork")!=null,label+" admitted");
                    Call(window,"Close");
                    Finish(label);
                }
                void ProtectHole(bool enabled)
                {
                    Until(context,input,CanEdit);
                    var draft = AccessTools.Method(zones,"BeginEdit").Invoke(null,null);
                    var kind = Enum.Parse(zones.Assembly.GetType(zones.Namespace+".ZoneKind",true),"Build");
                    Require((bool)Call(draft,"Paint",44,40,44,40,kind,!enabled) &&
                        (bool)AccessTools.Method(zones,"Confirm").Invoke(null,new[] { draft }),"commit wall-hole permission");
                    Until(context,input,CanEdit);
                }
                var walls = body.inventory[10];
                walls.SetDefaults(ItemID.StoneWall);
                walls.stack = 8;
                int wall = walls.createWall;
                foreach (var neighbor in new[] { new Point(42,40),new Point(45,40),new Point(44,39),new Point(44,41) })
                    WorldGen.PlaceWall(neighbor.X,neighbor.Y,wall);
                ProtectHole(true);
                Place(context,host,input,Asset(host,
                    new CaptureCell { X=1,Y=1,Layers=CaptureLayer.Wall,WallType=(ushort)wall },
                    new CaptureCell { Layers=CaptureLayer.Wall,WallType=(ushort)wall }),42,39);
                Dispatch("protected automatic wall fill");
                Require(Main.tile[43,40].wall==0 && Main.tile[44,40].wall==0 && Main.tile[42,39].wall==wall && walls.stack==7,
                    $"no side fill or extra debit in forbidden hole but another wall progressed: {Main.tile[43,40].wall}/{Main.tile[44,40].wall}/{Main.tile[42,39].wall} stack={walls.stack}");
                ProtectHole(false);
                Dispatch("released automatic wall fill");
                Require(Main.tile[43,40].wall==wall && Main.tile[44,40].wall==wall && walls.stack==5,
                    "removing the zone restores the genuine two-wall native debit");
                Console.WriteLine("PASS companion wall side fill forbidden then allowed; other target and 1+2 native wall debits");

                Call(host,"ClearProjection");
                SubstitutionCatalog(context,host,input);
                Call(host,"SetSameTypeReplacement",false);
                Call(host,"SetRemoveConflicts",true);
                int priorHands = demolitionHands;
                var wood = SubstitutionItem(ItemID.WoodPlatform);
                var platform = Asset(host,new CaptureCell { Layers=CaptureLayer.Tile,TileType=TileID.Platforms,FrameY=(short)(18*wood.placeStyle) });
                void Offer(int slot,int type)
                {
                    body.inventory[slot].SetDefaults(type);
                    body.inventory[slot].stack=3;
                }
                void PlatformScene()
                {
                    Main.tile[43,42].ClearEverything();
                    Place(context,host,input,platform,43,42);
                }
                Offer(12,ItemID.BonePlatform);
                PlatformScene();
                Dispatch("wrong style only");
                Require(!Main.tile[43,42].active() && body.inventory[12].stack==3 && demolitionHands==priorHands,
                    "same createTile alone never authorizes a wrong platform or a demolition loop");
                Offer(13,ItemID.WoodPlatform);
                Dispatch("exact style later");
                Require(Main.tile[43,42].active() && Main.tile[43,42].type==TileID.Platforms && Main.tile[43,42].frameY==18*wood.placeStyle &&
                    body.inventory[12].stack==3 && body.inventory[13].stack==2 && demolitionHands==priorHands,
                    "a later exact platform is selected, consumed once and retained");
                Call(host,"ClearProjection");
                body.inventory[13].TurnToAir();
                Call(host,"SetSameTypeReplacement",true);
                Call(host,"SetReplacementCategories",0);
                PlatformScene();
                Dispatch("disabled platform category");
                Require(!Main.tile[43,42].active() && body.inventory[12].stack==3,"disabled category rejects the otherwise valid alternative");
                Call(host,"SetReplacementCategories",4095);
                Offer(12,ItemID.CloudPlatform);
                Dispatch("excluded platform");
                Require(!Main.tile[43,42].active() && body.inventory[12].stack==3,"explicitly excluded variant does not enter through createTile");
                Offer(13,ItemID.BonePlatform);
                Dispatch("approved platform");
                Require(Main.tile[43,42].active() && Main.tile[43,42].type==TileID.Platforms &&
                    Main.tile[43,42].frameY==18*SubstitutionItem(ItemID.BonePlatform).placeStyle && body.inventory[13].stack==2 &&
                    body.inventory[12].stack==3 && demolitionHands==priorHands,"only a permitted substitute is placed and retained");
                Call(host,"ClearProjection");
                Main.tile[43,42].ClearEverything();
                Require(WorldGen.PlaceObject(60,42,TileID.Chairs,true,0,direction:-1),"native source chair");
                var library=(LibraryState)Get(host,"Library");
                var chair=NativeBlueprintWorldMatchChecks.CaptureCompletionAsset(context,host,input,library,()=>Step(context,input),60,41,1,2,"施工椅子");
                Require(OpenCapturedAppearance(library,chair).Objects.Any(o=>o.Type==TileID.Chairs && o.Reliable && o.Id>0),
                    "chair uses actual positive object metadata");
                Offer(14,ItemID.GlassChair);
                var glass = SubstitutionItem(ItemID.GlassChair);
                // Vanilla chair styles include extra vertical spacing.
                // Compare against a second native placement, not a guessed stride.
                Require(WorldGen.PlaceObject(63,42,glass.createTile,true,glass.placeStyle,direction:-1),"native reference glass chair");
                Place(context,host,input,chair,43,41);
                Dispatch("glass chair");
                Require(Main.tile[43,41].active() && Main.tile[43,42].active() && Main.tile[43,42].type==glass.createTile &&
                    Main.tile[43,41].frameY==Main.tile[63,41].frameY && Main.tile[43,42].frameY==Main.tile[63,42].frameY &&
                    Main.tile[43,41].frameX==Main.tile[60,41].frameX && Main.tile[43,42].frameX==Main.tile[60,42].frameX &&
                    body.inventory[14].stack==2 && demolitionHands==priorHands && Scene(host).Length==0,
                    $"whole glass chair with source direction and one debit, no later removal: {Main.tile[43,41].frameX}/{Main.tile[43,41].frameY} expected={Main.tile[60,41].frameX}/{Main.tile[63,41].frameY} stack={body.inventory[14].stack} scene={Scene(host).Length}");
                Console.WriteLine("PASS companion exact, missing, excluded, disabled and permitted variants; positive glass chair and no replace loop");
            }
            finally
            {
                Call(window,"Close");
                Call(crew,"Recall",first); Call(crew,"Recall",second);
                owner.position = originalPosition;
                Main.spawnTileX=oldSpawn.X; Main.spawnTileY=oldSpawn.Y;
                if (CanEdit()) Forbid(true);
                Call(host,"SetRemoveConflicts",false); Call(host,"SetSameTypeReplacement",false); Call(host,"SetReplacementCategories",4095);
                Call(host,"ClearProjection");
            }
        }
    }
}
