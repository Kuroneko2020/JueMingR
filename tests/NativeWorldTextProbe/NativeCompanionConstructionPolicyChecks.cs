using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using JueMingR.Features.Blueprint;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using Terraria.Utilities;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        private enum PolicyChange { Keep, Before, Disable, ChairOnly, Bound, Exact, Cloud, Swap, AfterDebit, Stop }

        private static void CompanionConstructionPolicy(object context, object host, object tools, object input)
        {
            var crew = Get(context,"Companions");
            var profiles = Get(crew,"profiles");
            var zones = crew.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionZones",true);
            bool Editable() => (bool)AccessTools.Property(zones,"CanEdit").GetValue(null);
            bool Forbidden() => (bool)Get(AccessTools.Property(zones,"Current").GetValue(null),"ForbidBuild");
            void SetForbidden(bool value)
            {
                Until(context,input,Editable);
                if (Forbidden()==value) return;
                Require((bool)AccessTools.Method(zones,"SetForbidBuild").Invoke(null,new object[]{value}),"A world permission");
                Until(context,input,()=>Editable() && Forbidden()==value);
            }

            // A may also run without the earlier crew fixture. Remove only
            // QuickItem's recall stub for real Spawn, then restore its prior state.
            var quick = new Harmony("JueMingR.Tests.QuickItemOutlets");
            var spawn = AccessTools.Method(typeof(Player),"Spawn",new[]{typeof(PlayerSpawnContext)});
            var stub = Harmony.GetPatchInfo(spawn)?.Prefixes.SingleOrDefault(p=>p.owner==quick.Id);
            var human = Main.LocalPlayer;
            var old = (human.inventory,human.position,human.velocity,human.selectedItemState,Main.spawnTileX,Main.spawnTileY,Main.rand);
            var pools = (Main.item,Main.projectile,Main.npc,Main.gore);
            var policy = (BlueprintSubstitutionPolicy)Get(host,"substitutionPolicy");
            var remove = (bool)Get(host,"RemoveConflictsEnabled");
            var auto = (bool)Get(host,"AutoBuildEnabled");
            bool? forbid = null;
            Console.WriteLine("A BEGIN construction policy seed=266 terrain=flat dirt y77 owner=88.5 worker=71.5 target=90,76");
            using (NativeBlueprintWorldMatchChecks.EmptyWorld(host,200,160))
            try
            {
                if (stub!=null) quick.Unpatch(spawn,stub.PatchMethod);
                Main.item = Enumerable.Range(0,pools.item.Length).Select(i=>new WorldItem{whoAmI=i}).ToArray();
                Main.projectile = Enumerable.Range(0,pools.projectile.Length).Select(i=>new Projectile{whoAmI=i}).ToArray();
                Main.npc = Enumerable.Range(0,pools.npc.Length).Select(i=>new NPC{whoAmI=i}).ToArray();
                Main.gore = Enumerable.Range(0,pools.gore.Length).Select(i=>new Gore()).ToArray();
                human.inventory = Enumerable.Range(0,old.inventory.Length).Select(i=>new Item()).ToArray();
                human.selectedItemState = new Player.SelectedItemState(human);
                Main.rand = new UnifiedRandom(266);
                Reset(context,host,tools,input);
                Until(context,input,()=>Editable() && (bool)Get(profiles,"Ready") && (bool)Get(host,"RedSceneReady"));
                forbid = Forbidden();
                SetForbidden(false);
                Call(host,"SetRemoveConflicts",false);
                Call(host,"SetReplacementCategories",BlueprintSubstitutionPolicy.AllCategories);
                Call(host,"SetSameTypeReplacement",true);
                SubstitutionCatalog(context,host,input);
                for (int x=24;x<150;x++)
                for (int y=28;y<110;y++)
                {
                    Main.tile[x,y].ClearEverything();
                    if (y>=77) NativeToolsChecks.Tile(x,y,TileID.Dirt);
                }
                Main.spawnTileX=71; Main.spawnTileY=76;
                PositionPolicyPlayer(human,88.5f);
                human.inventory[13].SetDefaults(ItemID.RedPaint); human.inventory[13].stack=23;
                Require((bool)Call(crew,"Create","撤权施工"),"A create worker");
                var id = (Guid)Get(crew,"LastCreatedId");
                Until(context,input,()=>(bool)Call(profiles,"IsSaved",id));

                // The already matched stone extends the site over the worker.
                // Real placement and capture preserve the whole 1x2 furniture.
                var library = (LibraryState)Get(host,"Library");
                NativeToolsChecks.Tile(35,76,TileID.Stone);
                Require(WorldGen.PlaceObject(60,76,TileID.Chairs,true,0,direction:-1),"A wooden chair");
                WorldGen.paintTile(60,75,1,false,false);
                WorldGen.paintTile(60,76,1,false,false);
                LibraryEntry Chair(int width) => NativeBlueprintWorldMatchChecks.CaptureCompletionAsset(
                    context,host,input,library,()=>Step(context,input),35,75,width,2,"红椅"+width);
                var chair = Chair(26);
                var saved = OpenCapturedAppearance(library,chair);
                Require(saved.Objects.Any(o=>o.Reliable && o.Type==TileID.Chairs && o.Width==1 && o.Height==2) &&
                    saved.Cells.Count(c=>c.TileType==TileID.Chairs && c.TilePaint==1)==2,"A whole painted chair");
                NativeToolsChecks.Tile(61,76,TileID.Stone);
                WorldGen.paintTile(61,76,1,false,false);
                var mixed = Chair(27);
                var wood = SubstitutionItem(ItemID.WoodPlatform);
                LibraryEntry Single(string op) => Asset(host,new CaptureCell{Layers=CaptureLayer.Tile,TileType=TileID.Stone},
                    op=="paint_wall" ? new CaptureCell{X=25,Layers=CaptureLayer.Wall,WallType=WallID.Wood,WallPaint=1} :
                    new CaptureCell{X=25,Layers=CaptureLayer.Tile,TileType=TileID.Platforms,FrameY=(short)(18*wood.placeStyle),
                        TilePaint=(byte)(op=="paint_tile"?1:0),Slope=(byte)(op=="hammer"?1:0),FullbrightTile=op=="coat_tile"});

                Exception first = null;
                void Run(LibraryEntry entry, string operation, params PolicyChange[] arms)
                {
                    foreach (var arm in arms)
                    {
                        var label = (entry==chair?"chair":entry==mixed?"mixed":operation)+"-"+arm;
                        Console.WriteLine("A START "+label);
                        try
                        {
                            PolicyTrial(context,host,input,crew,human,id,entry,operation,arm,label);
                            Console.WriteLine("A PASS "+label);
                        }
                        catch (Exception error)
                        {
                            Console.Error.WriteLine("A FAIL "+label+" "+error);
                            if (first==null) first=error;
                        }
                        finally
                        {
                            // A fresh activation cannot inherit a previous
                            // failure's travel, animation, hand or live job.
                            if ((bool)Call(crew,"IsJoined",id)) Require((bool)Call(crew,"Recall",id),"A recall worker");
                            Call(host,"ClearProjection");
                            Until(context,input,()=>!(bool)Call(crew,"IsJoined",id) && (bool)Call(profiles,"IsSaved",id));
                        }
                    }
                }
                Run(chair,"paint_tile",PolicyChange.Keep,PolicyChange.Before,PolicyChange.Disable,PolicyChange.ChairOnly,
                    PolicyChange.Bound,PolicyChange.Exact,PolicyChange.AfterDebit,PolicyChange.Stop);
                Run(mixed,"paint_tile",PolicyChange.Keep,PolicyChange.AfterDebit);
                foreach (var op in new[]{"paint_tile","hammer","scrape_tile","coat_tile"})
                    Run(Single(op),op,PolicyChange.Keep,PolicyChange.Cloud,PolicyChange.Swap);
                Run(Single("paint_wall"),"paint_wall",PolicyChange.Keep,PolicyChange.Before,PolicyChange.Disable);
                if (first!=null) ExceptionDispatchInfo.Capture(first).Throw();
            }
            finally
            {
                try
                {
                    Call(host,"ClearProjection");
                    Call(host,"SetRemoveConflicts",remove);
                    Call(host,"SetReplacementCategories",policy.Categories);
                    Call(host,"SetSameTypeReplacement",policy.Enabled);
                    if (forbid.HasValue) SetForbidden(forbid.Value);
                    Call(host,"SetAutoBuild",auto);
                }
                finally
                {
                    (human.inventory,human.position,human.velocity,human.selectedItemState,Main.spawnTileX,Main.spawnTileY,Main.rand)=old;
                    (Main.item,Main.projectile,Main.npc,Main.gore)=pools;
                    if (stub!=null) quick.Patch(spawn,prefix:new HarmonyMethod(stub.PatchMethod));
                }
            }
        }

        private static void PositionPolicyPlayer(Player p,float x)
        {
            p.Bottom = new Vector2(x*16,77*16);
            p.velocity = Vector2.Zero;
            p.fallStart = p.fallStart2 = (int)(p.position.Y/16);
        }

        private static void PolicyTrial(object context,object host,object input,object crew,Player human,Guid id,
            LibraryEntry entry,string op,PolicyChange arm,string label)
        {
            const int x=90, y=76;
            bool chair=entry.Height==2, mixed=entry.Width==27, wall=op=="paint_wall";
            bool before=arm==PolicyChange.Before || arm==PolicyChange.Cloud;
            bool spent=arm==PolicyChange.AfterDebit || arm==PolicyChange.Stop;
            bool complete=arm==PolicyChange.Keep || arm==PolicyChange.Exact;
            bool consumes=op!="hammer" && op!="scrape_tile";
            int toolType=wall?ItemID.PaintRoller:op=="hammer"?ItemID.LunarHamaxeSolar:
                op=="scrape_tile"?ItemID.PaintScraper:ItemID.Paintbrush;
            var origin = new Point(x-25,chair?y-1:y);
            var target = new Point(x,origin.Y);
            PositionPolicyPlayer(human,88.5f);
            Main.rand = new UnifiedRandom(266);
            for (int i=x-1;i<=x+2;i++) for (int j=y-2;j<=y;j++) Main.tile[i,j].ClearEverything();
            NativeToolsChecks.Tile(origin.X,y,TileID.Stone);
            if (mixed) NativeToolsChecks.Tile(x+1,y,TileID.Stone);
            void Platform(bool cloud)
            {
                var tile=Main.tile[x,y];
                tile.ClearEverything();
                int style=SubstitutionItem(cloud?ItemID.CloudPlatform:ItemID.WoodPlatform).placeStyle;
                Require(WorldGen.PlaceTile(x,y,TileID.Platforms,true,true,0,style) && tile.active() &&
                    tile.type==TileID.Platforms && tile.frameY==18*style,"A platform style");
                if (op=="scrape_tile") tile.color(1);
            }
            if (chair)
            {
                int style=SubstitutionItem(arm==PolicyChange.Exact?ItemID.WoodenChair:ItemID.GlassChair).placeStyle;
                var data=Terraria.ObjectData.TileObjectData.GetTileData(TileID.Chairs,style);
                int top=style*data.CoordinateFullHeight;
                Require(WorldGen.PlaceObject(x,y,TileID.Chairs,true,style,direction:-1) &&
                    Main.tile[x,y-1].frameY==top && Main.tile[x,y].frameY==top+data.CoordinateHeights[0]+data.CoordinatePadding,
                    "A target chair");
            }
            else if (wall) NativeToolsChecks.Tile(x,y,TileID.Stone);
            else Platform(arm==PolicyChange.Cloud);
            // Give the other layer a real nonempty identity, including after
            // the external style swap. It must survive foreground work.
            void Backdrop()
            {
                for (int j=origin.Y;j<=y;j++)
                {
                    Main.tile[x,j].wall=WallID.Stone;
                    if (!wall) Main.tile[x,j].wallColor(9);
                }
            }
            Backdrop();
            var reference = OpenCapturedAppearance((LibraryState)Get(host,"Library"),entry);
            var wanted = reference.Cells.Single(c=>c.X==25 && c.Y==0);
            Call(host,"SetReplacementCategories",BlueprintSubstitutionPolicy.AllCategories);
            Call(host,"SetSameTypeReplacement",arm!=PolicyChange.Before);
            // The shared Place helper also reads a DEBUG-only retirement
            // counter. This incomplete projection must actually remain live.
            NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
            Require((bool)Call(host,"Place",entry),"A projection admission");
            Until(context,input,()=>Get(host,"ProjectionMode").ToString()=="Following");
            var projection=Get(host,"ProjectionCandidate");
            void Pointer(bool press) => Call(host,"AcceptWorldPointer",true,press,false,
                origin.X+(entry.Width-1)/2,origin.Y,Main.maxTilesX,Main.maxTilesY);
            Pointer(false);
            for (int i=0;i<3;i++) Step(context,input);
            Pointer(true);
            Until(context,input,()=>Get(host,"ProjectionMode").ToString()=="Fixed");
            var view=Get(projection,"View");
            var identity=(BlueprintProjectionIdentity)Get(projection,"Identity");
            bool SameBody() => (bool)Call(host,"TaskSameBody",projection,wanted,reference.Objects,(ushort)(wall?2:1));
            BlueprintSubstitutionPolicy Policy() => (BlueprintSubstitutionPolicy)Get(host,"substitutionPolicy");
            Require(Scene(host).Single()==projection && identity.AssetId==entry.AssetId && identity.ContentHash==entry.ContentHash &&
                (int)Get(projection,"OriginX")==origin.X &&
                (int)Get(projection,"OriginY")==origin.Y && SameBody()==!before &&
                Policy().Enabled==(arm!=PolicyChange.Before) && Policy().Categories==BlueprintSubstitutionPolicy.AllCategories &&
                !(bool)Get(host,"RemoveConflictsEnabled") && !(bool)Get(host,"AutoBuildEnabled"),"A initial policy and matching body");

            Require((bool)Call(crew,"Join",id),"A join: "+GetOptional(crew,"Feedback"));
            var body=(Player)Call(crew,"GetBody",id);
            var actor=Call(crew,"Owned",body);
            Require((bool)Call(crew,"SetBehavior",id,new CompanionBehavior{Follow=false,AttackEnabled=false,HealthRecoveryEnabled=false}),
                "A standby before dispatch");
            foreach (var item in body.inventory.Concat(body.armor).Concat(body.miscEquips)) item.TurnToAir();
            var tool=body.inventory[12]; tool.SetDefaults(toolType);
            var paint=body.inventory[13]; paint.SetDefaults(op=="coat_tile"?ItemID.GlowPaint:ItemID.RedPaint); paint.stack=10;
            body.selectedItemState=new Player.SelectedItemState(body);
            PositionPolicyPlayer(body,71.5f);
            var nearby=Activator.CreateInstance(host.GetType().GetNestedType("NearbySites",F),true);
            object Choice()=>Call(crew,"ReadConstruction",Get(actor,"Profile"),nearby,null,false);
            var choice=Choice();
            Require(Get(Get(choice,"Site"),"Blue")==projection && Call(crew,"ChangeConstruction",choice)==null,"A real nearby start");
            var job=Get(actor,"TaskWork");
            var step=Get(job,"Current");
            var state=Get(step,"State");
            var order=Get(state,"Order");
            Require(Get(state,"Projection")==projection && Get(state,"View")==view && !(bool)Get(order,"Recalling") &&
                Get(step,"Actor")==actor && (Guid)Get(Get(actor,"Profile"),"Id")==id &&
                !(bool)Get(Get(Get(actor,"Profile"),"Behavior"),"Follow"),"A ordinary standing start");
            // Missing fields cannot count as evidence of an idle hand.
            object Read(object a,string field)=>a.GetType().GetField(field,F).GetValue(a);
            object Hand()=>Read(actor,"TaskWorldHand");
            object Travel()=>Read(actor,"TaskTravel");
            object Job()=>Read(actor,"TaskWork");
            object Work()=>Read(state,"Work");
            int ticks=0, strokes=0, effects=0, idle=0, changed=-1, lastEffect=0, longest=0;
            object selected=null, bound=null;
            string Describe()=>$"chairTop={Main.tile[x,y-1].frameY}/{Main.tile[x,y-1].color()} "+
                $"tile={Main.tile[x,y].type}:{Main.tile[x,y].frameX}/{Main.tile[x,y].frameY} paint={Main.tile[x,y].color()} "+
                $"glow={Main.tile[x,y].fullbrightBlock()} slope={Main.tile[x,y].slope()} half={Main.tile[x,y].halfBrick()} "+
                $"wall={Main.tile[x,y].wall}/{Main.tile[x,y].wallColor()} extra={Main.tile[x+1,y].color()} "+
                $"left={paint.stack} owner={human.inventory[13].stack} slot={body.selectedItem} feet={body.Bottom}";
            Console.WriteLine($"A ORDER {label} asset={entry.AssetId}/{identity.ProjectionGeneration} worker={id}/{Get(actor,"Generation")} "+
                $"job={Get(job,"Id")} op={op} target={target} tool={tool.type} same={SameBody()} {Describe()}");

            // Only these individual cells may change. Check every update, not
            // just the final picture or net paint, including animation tails.
            var area=new Dictionary<Point,Tile>();
            for (int i=x-1;i<=x+2;i++) for (int j=y-2;j<=y+1;j++)
                area[new Point(i,j)]=(Tile)Main.tile[i,j].Clone();
            area[new Point(origin.X,y)]=(Tile)Main.tile[origin.X,y].Clone();
            var buyer = human.inventory.Select(item=>(item.type,item.stack,item.prefix)).ToArray();
            var worker = body.inventory.Select(item=>(item.type,item.stack,item.prefix)).ToArray();
            var touched=new HashSet<Point>();
            int previousSlot=body.selectedItem;
            bool illegal=false;
            var activePolicy=Policy();
            void CheckInventory()
            {
                Require(ReferenceEquals(human,Main.LocalPlayer) && ReferenceEquals(Main.player[body.whoAmI],body) &&
                    ReferenceEquals(body.inventory[12],tool) && ReferenceEquals(body.inventory[13],paint),
                    "A actor identity, tool and paint lineage");
                for (int i=0;i<buyer.Length;i++)
                {
                    var h=human.inventory[i]; var a=body.inventory[i];
                    Require(h.type==buyer[i].type && h.stack==buyer[i].stack && h.prefix==buyer[i].prefix &&
                        a.type==worker[i].type && a.prefix==worker[i].prefix &&
                        a.stack==worker[i].stack-(i==13 && consumes?effects:0),"A inventory mismatch");
                }
            }
            void CheckWorld(object hand,bool issued)
            {
                foreach (var pair in area)
                {
                    var p=pair.Key; var actual=Main.tile[p.X,p.Y]; var prior=pair.Value;
                    if (prior.isTheSameAs(actual)) continue;
                    Require(issued && (Point)Get(hand,"Point")==p && touched.Add(p),"A unexpected or repeated edit at "+p);
                    if (op=="hammer") { prior.slope(1); prior.frameX=actual.frameX; }
                    else if (op=="coat_tile") prior.fullbrightBlock(true);
                    else if (wall) prior.wallColor(1);
                    else prior.color((byte)(op=="scrape_tile"?0:1));
                    Require(prior.isTheSameAs(actual) && prior.frameY==actual.frameY,"A wrong edit/layer at "+p);
                    longest=Math.Max(longest,ticks-lastEffect); lastEffect=ticks;
                    effects++;
                }
                CheckInventory();
            }
            void Boundary()
            {
                long revision=Policy().Revision;
                if (arm==PolicyChange.Swap)
                {
                    Platform(true); Backdrop();
                    // The external replacement is not an AI strike. Establish
                    // a new style baseline only after proving the other facts.
                    var prior=area[target];
                    Require(prior.frameY!=Main.tile[x,y].frameY,"A distinct platform styles");
                    prior.frameY=Main.tile[x,y].frameY;
                    Require(prior.isTheSameAs(Main.tile[x,y]),"A only platform style changed");
                }
                else if (arm==PolicyChange.ChairOnly)
                    Call(host,"SetReplacementCategories",BlueprintSubstitutionPolicy.AllCategories & ~(1<<(int)BlueprintSubstitutionCategory.Chair));
                else if (arm==PolicyChange.Stop)
                    Require(Call(crew,"ChangeConstruction",Choice())==null && Job()==null,"A stop the original order");
                else if (arm!=PolicyChange.Keep) Call(host,"SetSameTypeReplacement",false);
                changed=ticks;
                bool revise=arm!=PolicyChange.Keep && arm!=PolicyChange.Swap && arm!=PolicyChange.Stop;
                bool enabled=!revise || arm==PolicyChange.ChairOnly;
                var policy=activePolicy=Policy();
                Console.WriteLine($"A BOUNDARY {label} t={ticks} hand={Hand()!=null} sameWork={Work()==selected} "+
                    $"revision={revision}->{policy.Revision} on={policy.Enabled} categories={policy.Categories} same={SameBody()} {Describe()}");
                Require(Get(projection,"View")==view && (bool)Get(Get(order,"Site"),"Current") &&
                    (arm==PolicyChange.Stop || Job()==job && Get(job,"Current")==step) &&
                    policy.Enabled==enabled && (policy.Revision>revision)==revise &&
                    policy.Categories==(arm==PolicyChange.ChairOnly?4095 & ~(1<<(int)BlueprintSubstitutionCategory.Chair):4095) &&
                    SameBody()==(complete || arm==PolicyChange.Stop) && !(bool)Get(host,"RemoveConflictsEnabled"),
                    "A applied policy and stable job/site");
                CheckWorld(null,false);
            }

            // Host planning is the update postfix. Never call Step here: it
            // would update the owner and host twice. No enemies or live shots.
            while (idle<12 && ticks<950)
            {
                ticks++;
                NativeToolExecutionChecks.Sample(context,input,new Vector2(480,540),false);
                NativeQuickItemChecks.BeginWorldStep();
                human.Update(0);
                var work=Work(); var hand=Hand(); var travel=Travel();
                if (!before && selected==null && hand==null && work!=null && travel!=null && !(bool)Get(travel,"Arrived"))
                {
                    Require((string)Get(work,"Operation")==op && (Point)Get(work,"Point")==target &&
                        Get(work,"Selected")==tool && Get(travel,"Attempt")==step && SameBody(),"A initial travel target");
                    selected=work;
                    Console.WriteLine($"A TRAVEL {label} t={ticks} feet={Get(travel,"Feet")} layer={Get(order,"Layer")} {Describe()}");
                }
                if (selected!=null && !spent && arm!=PolicyChange.Bound && changed<0 && body.Bottom.X>72*16)
                {
                    Require(hand==null && work==selected && Read(work,"Hand")==null && strokes==0 && bound==null &&
                        travel!=null && !(bool)Get(travel,"Arrived") && Get(travel,"Attempt")==step &&
                        body.itemAnimation==0 && paint.stack==10 && effects==0,"A revoke on the same unissued trip");
                    Boundary();
                }
                if (hand!=null && hand!=bound)
                {
                    bound=hand;
                    Require(Get(hand,"Execution")==step && Get(hand,"Source")==tool && Get(work,"Hand")==hand &&
                        (string)Get(hand,"Operation")==op && (!consumes || Get(hand,"Auxiliary")==paint),"A hand identity");
                    Console.WriteLine($"A BIND {label} t={ticks} point={Get(hand,"Point")} sameWork={work==selected} {Describe()}");
                    if (arm==PolicyChange.Bound && changed<0)
                    {
                        Require(work==selected && SameBody() && !(bool)Get(hand,"Submitted") && !(bool)Get(hand,"Pressed") &&
                            strokes==0 && effects==0 && body.itemAnimation==0,"A bound, not yet pressed");
                        Boundary();
                    }
                }
                CheckWorld(null,false);
                Require(Policy().Equals(activePolicy) && !(bool)Get(host,"RemoveConflictsEnabled"),"A stable policy before use");
                body.Update(body.whoAmI);
                bool issued=hand!=null && (bool)Get(hand,"Submitted") && (uint)Get(hand,"NativeAt")==Main.GameUpdateCount;
                if (issued)
                {
                    var p=(Point)Get(hand,"Point");
                    // A native hammer attempt can miss. Its next pulse may
                    // retry until the first effect, never after a paid hit.
                    bool legal=!touched.Contains(p) && ((complete || spent && changed<0) &&
                        (p==target || chair && p==new Point(x,y)) || mixed && p==new Point(x+1,y));
                    illegal |= !legal;
                    strokes++;
                    Console.WriteLine($"A USE {label} t={ticks} point={p} sameWork={work==selected} allowed={legal} "+
                        $"confirmed={Get(hand,"EffectConfirmed")} {Describe()}");
                }
                CheckWorld(hand,issued);
                if (spent && changed<0 && effects>0)
                {
                    Require(issued && Hand()==hand && work==selected && (bool)Get(hand,"EffectConfirmed") &&
                        touched.Contains(target) && effects==1 && paint.stack==9 && body.itemAnimation>0,
                        "A first paid native result, animation still owns the hand");
                    Boundary();
                }
                Require(!Main.projectile.Any(p=>p.active),"A unexpected live projectile");
                Call(context,"UpdateRuntime");
                constructionInputTail?.Invoke();
                idle=Job()==null && Hand()==null && Travel()==null ? idle+1 : 0;
            }
            CheckWorld(null,false);
            var profile=(CompanionProfile)Call(crew,"Find",id);
            string report=(string)Call(crew,"ConstructionResult",profile);
            int moves=(int)Get(state,"Moves");
            string result=(string)Get(job,"State");
            int remaining=Scene(host).Length;
            Console.WriteLine($"A END {label} ticks={ticks} longestEditGap={Math.Max(longest,ticks-lastEffect)} "+
                $"strokes={strokes} effects={effects} moves={moves} idle={idle} following={profile.Behavior.Follow} "+
                $"scene={remaining} state={result} {Describe()} report={report}");
            Require(idle==12 && profile.Behavior.Follow && body.active && !body.dead && body.selectedItem==previousSlot &&
                !body.selectedItemState.HasBufferedChange && !body.selectedItemState.HasActiveOverride && body.itemAnimation==0,
                "A follow and hand return");
            Require(before || selected!=null && changed>=0,"A intervention reached");
            Require(!illegal,"A new native use on an ineligible or finished target: "+label);
            int expected=(complete?(chair?2:1):spent?1:0)+(mixed?1:0);
            Require(effects==expected && (arm==PolicyChange.Stop || moves==expected) &&
                (!mixed || touched.Contains(new Point(x+1,y))) && (expected==0 || touched.Contains(target)),
                "A exactly the eligible edits and corresponding hand settlements");
            Require(!string.IsNullOrEmpty(report) && remaining==(complete?0:1) &&
                (arm==PolicyChange.Stop ? result=="cancelled" && report.Contains("已停止施工") :
                complete ? result=="succeeded" && report.Contains("已搭建完成") :
                result=="partial" && !report.Contains("已搭建完成")),"A final report and projection retirement");
        }
    }
}
