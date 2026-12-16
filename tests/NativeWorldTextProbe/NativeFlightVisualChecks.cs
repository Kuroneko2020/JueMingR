using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using JueMingR.Features.Combat;
using JueMingR.Platform.Combat;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Utilities;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeFlightVisualChecks
    {
        // Observe the real renderer with a game-owned butterfly. The later
        // native frames cannot replace the frozen curve or its visible end.
        internal static void Run(object context,ProbeGraphics graphics,string output)
        {
            typeof(NativeCombatProductionPredictionChecks).GetMethod("Initialize",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
            NativeCombatLiveContextChecks.FlightWorld();Main.Map=new Terraria.Map.WorldMap(400,240);
            Main.screenWidth=960;Main.screenHeight=640;Main.screenPosition=new Vector2(2720,2000);
            Main.GameViewMatrix.Zoom=new Vector2(1.5f);Main.hideUI=Main.mapFullscreen=false;
            var p=Main.LocalPlayer;p.position=new Vector2(3140,2400-p.height);p.velocity=Vector2.Zero;
            p.ResetFallDamage();p.inventory[p.selectedItem].TurnToAir();p.ZoneHallow=true;
            var host=Get(context,"CombatObservation");var world=Get(host,"World");var routes=Get(host,"Routes");
            Set(host,"LayerStatus",Enum.Parse(Get(host,"LayerStatus").GetType(),"Ready"));
            var rows=new List<string>{"scene,frame,age,computed,last,projected,quality,confidence,stop,deviation"};
            var decisions=new List<string>{"scene,frame,tick,deadline,pulse,requested,published,ink,arrows,tangent,sourceSteps"};
            var pixels=new Color[960*640];
            void Draw(){Call(world,"Draw");}
            void Observe()
            {
                Call(Get(context,"nativeNpcs"),"BeginTick");Call(host,"Update",(ulong)Main.GameUpdateCount);
                Call(world,"Prepare");graphics.Render(Draw,Main.GameViewMatrix.ZoomMatrix);
            }
            void Window(bool extra,bool model)
            {
                string scene=(model?"butterfly":"trend")+(extra?"-extra":"-single");
                NPC.ClearAll();Projectile.ClearAll();Main.dayTime=true;Main.rand=new UnifiedRandom(1886);
                var n=Main.npc[2]=new NPC();n.SetDefaults(model?356:363);n.whoAmI=2;n.active=true;n.target=0;
                n.Center=new Vector2(3310,2250);n.velocity=Vector2.Zero;
                // A deliberately unsupported motion has no structural model.
                // Do not let its long action horizon become a full display.
                if(!model){n.friendly=false;n.aiStyle=68;n.ai[0]=1;n.noGravity=n.noTileCollide=true;n.velocity=new Vector2(-2,1);}
                if(extra)
                {
                    var boss=Main.npc[4]=new NPC();boss.SetDefaults(13);boss.whoAmI=4;boss.active=true;boss.target=0;
                    boss.Center=new Vector2(2900,2160);boss.velocity=new Vector2(3,1);p.ZoneCorrupt=true;
                }
                int frames=model?410:30,bridges=0,shown=0,longest=0,clipped=0,turned=0;bool saved=false;
                for(int frame=0;frame<frames;frame++)
                {
                    NativeQuickItemChecks.BeginWorldStep();Main.EverLastingTicker++;
                    NPC.UpdateProtectedSpawnSlots();NPC.ClearFoundActiveNPCs();NPC.UpdateFoundActiveNPCs();
                    if(model)n.UpdateNPC(2);else n.position+=n.velocity;
                    Observe();
                    int drawn=((int[])Get(world,"ProjectedEnd"))[2];var visible=(bool[])Get(world,"ProjectedSlots");
                    object route=null;
                    for(int index=0;index<(int)Get(routes,"Count");index++)
                    {
                        var item=Call(routes,"Read",index);
                        if(((NpcTrajectory)Get(item,"Path")).Identity.Slot==2)route=item;
                    }
                    if(model && frame>=90 && n.localAI[0]<=7)
                    {
                        graphics.ReadRenderedPixels(pixels);
                        var at=Vector2.Transform(n.Center-Main.screenPosition,Main.GameViewMatrix.ZoomMatrix);
                        int ink=0;
                        for(int y=Math.Max(0,(int)at.Y-40);y<Math.Min(640,(int)at.Y+41);y++)
                        for(int x=Math.Max(0,(int)at.X-40);x<Math.Min(960,(int)at.X+41);x++)
                            if(pixels[y*960+x].A>0)ink++;
                        bool tangent=route!=null && (bool)Get(route,"Tangent");
                        var source=route==null?null:(NpcTrajectory)GetOptional(route,"Source");
                        decisions.Add(string.Join(",",scene,frame,Main.GameUpdateCount,n.localAI[0],n.localAI[1],Get(routes,"Requested"),Get(routes,"Count"),
                            ink,Get(world,"ProjectedArrows"),tangent,source?.Count-1));
                        if(tangent)
                        {
                            var cache=(NpcPredictionCache)Get(Get(host,"Prediction"),"Cache");
                            Require(!ReferenceEquals(cache.Read(0),Get(route,"Path")) && !ReferenceEquals(cache.Read(1),Get(route,"Path")),
                                "visual-only continuation cannot enter either selected reader");
                            if(n.localAI[0]==1)bridges++;
                        }
                        if(frame>=92 && frame<=97 || frame>=322 && frame<=328)
                        {
                            Require(tangent && visible[2] && drawn>=(frame<=97?10:Math.Min(10,(int)n.localAI[1])) && ink>0,scene+" seeded approach crosses the random boundary with real pixels at "+frame);
                            if(!extra)Require((int)Get(world,"ProjectedArrows")>0,"slow moving tangent retains its direction vane");
                            if(frame==97 || frame==328)graphics.Image(Path.Combine(output,scene+"-"+frame+".png"),Draw,Main.GameViewMatrix.ZoomMatrix);
                        }
                    }
                    if(route==null || !visible[2])
                    {
                        rows.Add(scene+","+frame+",-1,0,0,"+drawn+",none,0,none,0");
                        continue;
                    }
                    var path=(NpcTrajectory)Get(route,"Path");int last=(int)Get(route,"Last"),age=(int)(Main.GameUpdateCount-path.SampleTick);
                    float confidence=(float)Get(route,"Confidence");
                    Require((bool)Get(routes,"Shared")!=extra && ReferenceEquals(path.Identity.Token,n) && last>=1 &&
                        last<path.Count && drawn==last && last>age,scene+" current identity and exact projected bound");
                    shown++;longest=Math.Max(longest,last-age);
                    int limit=path.Quality==PredictionQuality.LimitedObservation?12:path.Quality==PredictionQuality.ObservedTrend?24:120;
                    Require(last<=limit && (limit==120 || confidence<.65f),scene+" no low-confidence tail inflation");
                    if(last+1<path.Count)clipped++;
                    var from=path[age];var end=path[last];
                    float bend=Vector2.Distance(new Vector2(end.Bounds.CenterX,end.Bounds.CenterY),
                        new Vector2(from.Bounds.CenterX,from.Bounds.CenterY)+(last-age)*new Vector2(from.Vx,from.Vy));
                    rows.Add(string.Join(",",scene,frame,age,path.Count-1,last,drawn,path.Quality,confidence,path.Stop,bend));
                    if(extra && !visible[4])continue;
                    if(bend>3)turned++;
                    if(frame==125 || !saved && (bend>=8 || !model))
                    {
                        saved=true;
                        graphics.ReadRenderedPixels(pixels);
                        Require(pixels.Any(c=>c.A>0),scene+" visible XNA output");
                        graphics.Image(Path.Combine(output,scene+(frame==125?"-125":"")+".png"),Draw,Main.GameViewMatrix.ZoomMatrix);
                    }
                }
                Console.WriteLine("FLIGHT "+scene+" frames="+frames+" shown="+shown+" longest="+longest+" clipped="+clipped+" turned="+turned);
                if(model)Require(bridges>=2,scene+" native sequence crosses multiple random motor rolls");
                Require(shown>0 && (model?turned>0 && longest>24:clipped>0),scene+" observable model bend or bounded trend");
            }
            var walking=new List<string>{"type,extra,frame,tick,x,vx,vy,requested,computed,last,age,quality,stop,arc,endpoint,projected,ink,arrows"};
            void Walk(int type,bool extra)
            {
                NPC.ClearAll();Projectile.ClearAll();Main.dayTime=false;Main.rand=new UnifiedRandom(1886);
                var n=Main.npc[2]=new NPC();n.SetDefaults(type);n.whoAmI=2;n.active=true;n.target=0;
                n.position=new Vector2(3490,2400-n.height);n.direction=-1;
                if(extra)
                {
                    var boss=Main.npc[4]=new NPC();boss.SetDefaults(13);boss.whoAmI=4;boss.active=true;boss.target=0;
                    boss.Center=new Vector2(2890,2150);boss.velocity=new Vector2(3,1);p.ZoneCorrupt=true;
                }
                string scene="walk-"+type+(extra?"-extra":"-single");
                int moving=0,shortFrames=0,missing=0,advances=0;long previous=0;
                for(int frame=0;frame<84;frame++)
                {
                    NativeQuickItemChecks.BeginWorldStep();Main.EverLastingTicker++;
                    NPC.UpdateProtectedSpawnSlots();NPC.ClearFoundActiveNPCs();NPC.UpdateFoundActiveNPCs();n.UpdateNPC(2);
                    if(frame<48)continue;
                    Observe();
                    int drawn=((int[])Get(world,"ProjectedEnd"))[2];bool shown=((bool[])Get(world,"ProjectedSlots"))[2];
                    object route=null;
                    for(int j=0;j<(int)Get(routes,"Count");j++)
                    {
                        var item=Call(routes,"Read",j);
                        if(((NpcTrajectory)Get(item,"Path")).Identity.Slot==2)route=item;
                    }
                    var path=route==null?null:(NpcTrajectory)Get(route,"Path");
                    int age=path==null?-1:(int)(Main.GameUpdateCount-path.SampleTick),last=path==null?0:(int)Get(route,"Last");
                    float arc=0;
                    for(int i=age+1;path!=null && i<=last;i++)
                    {
                        var point=path[i];var a=path[i-1].Bounds;
                        if(point.NewSegment)break;
                        arc+=new Vector2(point.Bounds.X-a.X,point.Bounds.Y-a.Y).Length();
                    }
                    graphics.ReadRenderedPixels(pixels);
                    var at=Vector2.Transform(n.Center-Main.screenPosition,Main.GameViewMatrix.ZoomMatrix);
                    int ink=0;
                    for(int y=(int)at.Y-4;y<=(int)at.Y+4;y++)
                    for(int x=(int)at.X-90;x<=(int)at.X-24;x++)if(pixels[y*960+x].A>=64)ink++;
                    long endpoint=path==null?0:path.SampleTick+last;
                    walking.Add(string.Join(",",type,extra,frame,Main.GameUpdateCount,n.position.X,n.velocity.X,n.velocity.Y,Get(routes,"Requested"),
                        path?.Count-1,last,age,path?.Quality,path?.Stop,arc,endpoint,drawn,ink,GetOptional(world,"ProjectedArrows")));
                    if(frame==69)graphics.Image(Path.Combine(output,scene+".png"),Draw,Main.GameViewMatrix.ZoomMatrix);
                    if(frame>=56 && n.velocity.X<-.45f && n.velocity.Y==0)
                    {
                        moving++;
                        if(!shown || drawn!=last)missing++;
                        if(arc<16 || ink==0)shortFrames++;
                        if(previous>0 && endpoint>previous)advances++;
                        previous=endpoint;
                    }
                }
                Console.WriteLine(scene+" moving="+moving+" short="+shortFrames+" missing="+missing+" advances="+advances);
                Require(moving==28 && shortFrames==0 && missing==0 && advances>=2,scene+" every stable native step has ink beyond one tile and a rolling endpoint");
            }
            void Corrections(bool extra,bool wind)
            {
                int previous=Main.netMode;var sections=Main.sectionManager;float previousWind=Main.windSpeedTarget;
                try
                {
                    NPC.ClearAll();
                    Main.sectionManager=new WorldSections(Netplay.GetSectionX(Main.maxTilesX-1)+1,Netplay.GetSectionY(Main.maxTilesY-1)+1);
                    Main.sectionManager.SetAllSectionsLoaded();Main.netMode=1;
                    var create=typeof(NPC).GetMethod("NewNPCInstanceInSlot",BindingFlags.Static|BindingFlags.NonPublic);
                    NPC Spawn(int slot,int type,Vector2 center)
                    {
                        var npc=(NPC)create.Invoke(null,new object[]{slot,(byte)(slot+12)});
                        npc.SetDefaults(type);npc.whoAmI=slot;npc.active=true;npc.target=0;npc.friendly=false;
                        npc.spawnNeedsSyncing=false;npc.Center=center;return npc;
                    }
                    var flyer=Spawn(2,wind?604:356,new Vector2(3170,2260));
                    flyer.ai[0]=-1;flyer.ai[1]=1;flyer.ai[3]=1;flyer.localAI[0]=200;
                    flyer.velocity=new Vector2(-1,1);Main.windSpeedTarget=.3f;
                    var near=new Vector2(3230,2250);var far=new Vector2(5100,2200);
                    var peer=Spawn(3,3,near);peer.dontTakeDamage=true;peer.damage=30;
                    if(extra)Spawn(4,13,new Vector2(2910,2160)).velocity=new Vector2(4,2);
                    bool Sent(int id)=>((bool[])Get(world,"ProjectedSlots"))[id];
                    void Recover()
                    {
                        for(int i=0;i<15;i++)
                        {
                            NativeQuickItemChecks.BeginWorldStep();Observe();
                            if(Sent(2) && (!extra || Sent(4)))return;
                        }
                        Require(false,"flight correction recovery extra="+extra+" wind="+wind);
                    }
                    Recover();
                    void Withdraw()
                    {
                        graphics.Render(Draw,Main.GameViewMatrix.ZoomMatrix);
                        Require(!Sent(2) && (!extra || Sent(4)),"changed flight premise must retire only its own prepared line");
                        Recover();
                    }
                    if(wind)
                    {
                        Main.windSpeedTarget+=.001f;
                        graphics.Render(Draw,Main.GameViewMatrix.ZoomMatrix);Require(Sent(2),"small wind drift remains drawable");
                        Main.windSpeedTarget=-.6f;Withdraw();
                    }
                    else
                    {
                        void Move(Vector2 destination,bool relevant=true)
                        {
                            var old=peer.Center;peer.Center=destination;
                            var packet=CombatNetworkFixture.Serialize(23,3);peer.Center=old;
                            CombatNetworkFixture.Receive(packet);
                            Require(ReferenceEquals(peer,Main.npc[3]) && Vector2.DistanceSquared(peer.Center,destination)<1,"real neighboring NPC sync");
                            if(relevant)Withdraw();
                            else
                            {
                                graphics.Render(Draw,Main.GameViewMatrix.ZoomMatrix);
                                Require(Sent(2),"a distant peer remains outside the entire flight sweep after NPC sync");
                            }
                        }
                        Move(far);Move(far+Vector2.UnitX,false);Move(near);
                        peer.SetDefaults(3);peer.whoAmI=3;peer.active=true;peer.Center=near;peer.damage=30;
                        Withdraw();
                    }
                    Console.WriteLine("PASS flight lease correction extra="+extra+" wind="+wind);
                }
                finally{Main.netMode=previous;Main.sectionManager=sections;Main.windSpeedTarget=previousWind;}
            }
            void WaterSurface(int type,bool extra)
            {
                NativeCombatObservationChecks.Save(host,new ObservationOptions());
                NPC.ClearAll();Projectile.ClearAll();NativeCombatLiveContextChecks.FlightWorld();
                for(int x=0;x<400;x++)for(int y=140;y<150;y++)
                {
                    var tile=Main.tile[x,y];
                    if(x>=194)tile.liquid=255;else{tile.active(true);tile.type=1;}
                }
                p.position=new Vector2(3000,2240-p.height);p.ResetFallDamage();
                Main.dayTime=true;Main.rand=new UnifiedRandom(32791);
                var n=Main.npc[2]=new NPC();n.SetDefaults(type);n.whoAmI=2;n.active=true;n.target=0;
                n.Center=new Vector2(3230,2235);n.velocity=Vector2.Zero;
                if(extra)
                {
                    var boss=Main.npc[4]=new NPC();boss.SetDefaults(13);boss.whoAmI=4;boss.target=0;boss.active=true;
                    boss.Center=new Vector2(2930,2160);boss.velocity=new Vector2(-4,1);
                }
                NativeCombatObservationChecks.Save(host,new ObservationOptions(path:true));
                int still=0,launch=-1,resumed=-1;bool unknown=false;string name="surface-"+type+(extra?"-extra":"-single");
                for(int frame=0;frame<250 && resumed<0;frame++)
                {
                    NativeQuickItemChecks.BeginWorldStep();Main.EverLastingTicker++;
                    NPC.UpdateProtectedSpawnSlots();NPC.ClearFoundActiveNPCs();NPC.UpdateFoundActiveNPCs();n.UpdateNPC(2);
                    Observe();
                    if(frame<90)continue;
                    if(unknown && n.ai[1]==0 && Math.Abs(n.velocity.X)>.1f)launch=frame;
                    var painted=(bool[])Get(world,"ProjectedSlots");
                    if(n.ai[1]>=119)
                    {
                        Require(!painted[2],"no invented water strider direction on a possible random launch");
                        unknown=true;continue;
                    }
                    if(!painted[2] || extra && !painted[4])continue;
                    Require((bool)Get(routes,"Shared")!=extra && Math.Abs(n.Center.Y-2237.2f)<.01f,"native surface at rest");
                    for(int j=0;j<(int)Get(routes,"Count");j++)
                    {
                        var route=Call(routes,"Read",j);var path=(NpcTrajectory)Get(route,"Path");
                        if(path.Identity.Token!=n)continue;
                        int age=(int)(Main.GameUpdateCount-path.SampleTick),last=(int)Get(route,"Last");
                        Require(path.Quality==PredictionQuality.StructuredApproximation &&
                            last==((int[])Get(world,"ProjectedEnd"))[2] && last>age,"waterline projection owns the modeled prefix");
                        for(int k=age;k<=last;k++)
                            Require(Math.Abs(path[k].Bounds.CenterY-n.Center.Y)<.01f,"a stationary surface display cannot sink");
                        rows.Add(string.Join(",",name,frame,age,path.Count-1,last,last,path.Quality,Get(route,"Confidence"),path.Stop,0));
                        if(launch>=0)
                        {
                            // The next native roll has happened. A new modeled
                            // slide must leave the resting pixel horizontally.
                            float dx=path[last].Bounds.CenterX-path[age].Bounds.CenterX;
                            if(dx*n.velocity.X<=0 || Math.Abs(dx)<3)continue;
                            Require(age<=frame-launch,"resumed with a post-launch sample");
                            resumed=frame;
                        }
                        else if(still++!=0)continue;
                        graphics.ReadRenderedPixels(pixels);
                        var at=Vector2.Transform(n.Center-Main.screenPosition,Main.GameViewMatrix.ZoomMatrix);
                        int ink=0,submerged=0,ahead=0;
                        for(int x=(int)at.X-9;x<=(int)at.X+9;x++)
                        for(int y=(int)at.Y-6;y<=(int)at.Y+100;y++)
                            if(pixels[y*960+x].A>0)
                            {
                                if(y>at.Y+6)submerged++;
                                else{ink++;if((x-at.X)*Math.Sign(n.velocity.X)>5)ahead++;}
                            }
                        Require(ink>0 && submerged==0,name+" visible stationary mark and no descent on actual XNA pixels");
                        if(resumed>=0)Require(ahead>0,"real horizontal ink after a known native launch");
                        graphics.Image(Path.Combine(output,name+(resumed>=0?"-slide":"")+".png"),Draw,Main.GameViewMatrix.ZoomMatrix);
                    }
                }
                Console.WriteLine("SURFACE "+name+" stationary="+still+" unknown="+unknown+" launch="+launch+" resumed="+resumed);
                Require(still>0 && unknown && resumed>=launch && launch>=0,"waterline rest, unknown next impulse and restored slide");
            }
            try
            {
                NativeCombatObservationChecks.Save(host,new ObservationOptions(path:true));
                Window(false,true);Window(true,true);Window(false,false);Window(true,false);
                foreach(int type in new[]{78,140,489,3,132,186,187,188,189,200})Walk(type,false);
                Walk(78,true);
                Corrections(false,false);Corrections(true,false);Corrections(false,true);Corrections(true,true);
                WaterSurface(612,false);WaterSurface(613,true);
                Console.WriteLine("PASS actual single and secondary flight projection, endpoint, quality and real rendered pixels.");
            }
            finally
            {
                File.WriteAllLines(Path.Combine(output,"decisions.csv"),decisions);
                File.WriteAllLines(Path.Combine(output,"walking.csv"),walking);
                File.WriteAllLines(Path.Combine(output,"flight-visual.csv"),rows);
                NativeCombatObservationChecks.Save(host,new ObservationOptions());
            }
        }
    }
}
