using System;
using JueMingR.Features.Blueprint;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        private static void ConstructionAir(object context,object host,object input,object actor,
            Player owner,Player body,Player other,Func<object> dispatch,Func<bool> following)
        {
            const int left=86;
            var map=(RedRegionMap)Get(host,"redMap");
            foreach (var item in body.inventory) item.TurnToAir();
            body.inventory[0].SetDefaults(ItemID.SolarFlarePickaxe);
            body.armor[4]=new Item();
            body.miscEquips[3]=new Item();
            body.miscEquips[4]=new Item();
            // Start on the ground or on the selected platform itself.
            // After dispatch even the final contact and fall belong to
            // Player.Update. No injected jump, hover or hand acknowledgement.
            void Mine(int height,bool fromTop,bool wings=false,bool column=false,int life=0,bool cliff=false,
                bool broom=false)
            {
                // The ordinary fixture starts in the low-gravity layer.
                // Move the fall cases down to real normal-gravity terrain.
                int floor=cliff ? 88 : life==0 ? 86 : 112;
                int bottom=cliff ? floor+30 : floor;
                for (int x=42;x<155;x++)
                for (int y=46;y<=bottom+8;y++)
                {
                    Main.tile[x,y].ClearEverything();
                    if (y>=(cliff && x>=left-12 ? bottom : floor)) NativeToolsChecks.Tile(x,y,TileID.Dirt);
                }
                int top=floor-height;
                if (life>0)
                {
                    body.statLife=life;
                    body.immune=false;
                    body.immuneTime=0;
                }
                body.armor[3]=new Item(wings ? ItemID.LongRainbowTrailWings : 0);
                body.miscEquips[3]=new Item(broom ? ItemID.WitchBroom : 0);
                if (broom) Require(!body.mount.Active,"start with broom available but unmounted");
                body.Bottom=new Vector2((left+(cliff ? -13.5f : fromTop ? .5f : -4.5f))*16,(fromTop ? top : floor)*16);
                owner.Bottom=new Vector2((left-(cliff ? 17 : 6))*16,floor*16);
                other.Bottom=new Vector2((left-19)*16,floor*16);
                foreach (var p in new[]{owner,body,other})
                {
                    p.velocity=Vector2.Zero;
                    p.fallStart=p.fallStart2=(int)(p.position.Y/16f);
                }
                for (int y=top;y<(column?floor:top+1);y++)
                for (int x=y==top?left:left+1;x<=left+(life==0?1:0);x++)
                    Require(WorldGen.PlaceTile(x,y,TileID.Platforms,mute:true,forced:true,plr:0),"isolated platform");
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
                Call(host,"ToggleRed");
                Call(host,"AcceptRedPointer",true,false,left-23,top-2,200,160);
                Call(host,"AcceptRedPointer",false,true,left+28,floor-1,200,160);
                Call(host,"CommitRed");
                var order=dispatch();
                var job=Get(actor,"TaskWork");
                bool airborne=false;
                float lowest=body.Bottom.Y;
                int minLife=body.statLife;
                bool airTrip=false, mountedAtBreak=false, died=false;
                void ObserveFall()
                {
                    lowest=Math.Max(lowest,body.Bottom.Y);
                    minLife=Math.Min(minLife,body.statLife);
                    died|=body.dead;
                }
                int steps=0;
                while (steps<300 && GetOptional(actor,"TaskWork")!=null)
                {
                    steps++;
                    long read=(long)Get(order,"Inspected");
                    var before=body.Bottom;
                    Step(context,input);
                    if (GetOptional(actor,"TaskTravel") is object trip && (bool)Get(trip,"AirWork")) airTrip=true;
                    bool supported=Main.tile[left,top].active();
                    body.Update(body.whoAmI);
                    if (supported && !Main.tile[left,top].active())
                        mountedAtBreak=body.mount.Active && body.mount.Type==MountID.WitchBroom;
                    other.Update(other.whoAmI);
                    ObserveFall();
                    if (body.Bottom.Y<floor*16 && !Main.tile[left,top].active()) airborne=true;
                    Require(Vector2.Distance(before,body.Bottom)<32 && (long)Get(order,"Inspected")-read<=96,
                        "air work uses native movement and bounded red discovery");
                }
                Console.WriteLine($"COMPANION air height={height} fromTop={fromTop} wings={wings} column={column} steps={steps} state={Get(job,"State")}");
                if (life>0)
                {
                    for (int n=0;n<96;n++)
                    {
                        Step(context,input);
                        body.Update(body.whoAmI);
                        other.Update(other.whoAmI);
                        ObserveFall();
                    }
                    Console.WriteLine($"COMPANION air fall start={life} after={body.statLife} y={body.Bottom.Y} gravity={body.gravity}");
                    if (broom)
                    {
                        Console.WriteLine($"COMPANION broom atBreak={mountedAtBreak} lowest={lowest} life={body.statLife}");
                        Require(mountedAtBreak && !died && minLife>=life,
                            "available broom protects the worker before the last support is removed");
                    }
                    else if (life==20)
                    {
                        if (cliff)
                        {
                            // A clear jump column over a pit is not a launch
                            // point. Include the unassisted post-order fall.
                            Console.WriteLine($"COMPANION cliff airTrip={airTrip} floor={floor*16} lowest={lowest} died={died} minLife={minLife}");
                            Require(!airTrip && !died && minLife>=life && lowest<=floor*16+1 && !body.mount.Active &&
                                body.gravity>=.39f,"bare worker keeps ground on the way to a jump");
                        }
                        // A long preceding build may have enabled natural
                        // regeneration. Verify no injury and no lost support.
                        Require(body.statLife>=life && !body.dead && Main.tile[left,top].active() &&
                            (string)Get(job,"State")=="partial" && !airborne,"lethal drop keeps the last foothold");
                        Require((bool)Call(host,"RetireRedRegion",map.At(left,top)),"release blocked fall trial");
                        return;
                    }
                    else Require(!body.dead && body.statLife>0 && body.statLife<life && body.Bottom.Y==floor*16,
                        "survivable fall settles real damage on the receiving floor");
                }
                Require(airborne && !Main.tile[left,top].active() && !Main.tile[left+1,top].active() &&
                    Main.tile[left,floor].active() && map.At(left,top)==null && (string)Get(job,"State")=="succeeded" &&
                    GetOptional(actor,"TaskWork")==null && GetOptional(actor,"TaskTravel")==null &&
                    GetOptional(actor,"TaskWorldHand")==null && following(),"isolated red platform clears without a phantom exit");
            }
            Mine(11,false);
            Mine(11,true);
            Mine(11,true,column:true);
            Mine(22,false,wings:true);
            Mine(30,true,life:20);
            Mine(30,true,life:100);
            Mine(10,false,life:20,cliff:true);
            Mine(30,true,life:20,broom:true);
        }
    }
}
