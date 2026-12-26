using System;
using HarmonyLib;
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
        // A two-tile diagonal has a flat upper face and a sloped underside.
        // Move the outer foot less than one pixel across the next column.
        // Neither pose should require falling away and grappling back.
        private static void ConstructionLip(object context,object host,object input,object actor,
            Player owner,Player body,Player other,Func<object> dispatch,Func<bool> following,Action tick)
        {
            const int left=55,top=73,floor=96;
            var crew=Get(context,"Companions");
            var profile=(CompanionProfile)Get(actor,"Profile");
            var nav=Get(Get(actor,"Behavior"),"Navigator");
            var mobility=Get(actor,"Mobility");
            foreach (float start in new[]{56.34245f,56.38474f,60.08f})
            {
                bool below=start>60;
                body.RemoveAllGrapplingHooks();
                Call(host,"ClearProjection");
                for (int x=42;x<155;x++)
                for (int y=45;y<119;y++)
                {
                    Main.tile[x,y]=new Tile();
                    if (y>=floor) NativeToolsChecks.Tile(x,y,TileID.Stone);
                }
                for (int i=below ? 4 : 1;i<=(below ? 6 : 8);i++)
                {
                    NativeToolsChecks.Tile(left+i+1,top+i,TileID.WoodBlock);
                    if (below && i==4) continue;
                    NativeToolsChecks.Tile(left+i,top+i,TileID.WoodBlock);
                    Main.tile[left+i,top+i].slope(4);
                }
                foreach (var item in body.inventory) item.TurnToAir();
                body.inventory[0].SetDefaults(ItemID.SolarFlarePickaxe);
                body.statLife=body.statLifeMax2;
                body.immune=false;
                body.immuneTime=0;
                Require((bool)Call(crew,"SetBehavior",profile.Id,new CompanionBehavior {
                    Follow=false,AttackEnabled=false,HealthRecoveryEnabled=false,AutoTeleportEnabled=false
                }),"standby before diagonal work");
                body.Bottom=new Vector2(start*16,(below ? floor : top+1)*16);
                owner.Bottom=new Vector2(53.25f*16,floor*16);
                other.Bottom=new Vector2(45*16,floor*16);
                foreach (var player in new[]{owner,body,other})
                {
                    player.velocity=Vector2.Zero;
                    player.fallStart=player.fallStart2=(int)(player.position.Y/16);
                }
                Call(nav,"ResetPosition");
                Call(mobility,"Reset",Get(actor,"Generation"));
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
                for (int i=0;i<4;i++) tick();
                Require(Math.Abs(body.Bottom.X-start*16)<.01f,"preserve the fractional footing");
                Call(host,"ToggleRed");
                Call(host,"AcceptRedPointer",true,false,left,top,200,160);
                // Retain the original extent down to the owner's ground
                // level. A high remnant alone is outside dispatch range.
                Call(host,"AcceptRedPointer",false,true,left+86,floor-1,200,160);
                Call(host,"CommitRed");
                var order=dispatch();
                var job=Get(actor,"TaskWork");
                int steps=0,shots=0;
                bool live=false,underside=false;
                while (++steps<=1200 && GetOptional(actor,"TaskWork")!=null)
                {
                    long read=(long)Get(order,"Inspected");
                    var hook=(Projectile)GetOptional(mobility,"Hook");
                    bool attached=hook?.active==true && hook.ai[0]==2 &&
                        hook.Center.ToTileCoordinates()==new Point(left+5,top+5);
                    if (hook?.active==true && !live) shots++;
                    live=hook?.active==true;
                    tick();
                    if (attached && !Main.tile[left+5,top+5].active()) underside=true;
                    Require((long)Get(order,"Inspected")-read<=96 && !body.dead,"bounded work on diagonal");
                }
                int remaining=0;
                for (int x=left;x<=left+9;x++)
                for (int y=top;y<=top+8;y++) if (Main.tile[x,y].active()) remaining++;
                Console.WriteLine($"LIP start={start} steps={steps} shots={shots} underside={underside} remaining={remaining}");
                Require(remaining==0 && (string)Get(job,"State")=="succeeded" && following() &&
                    body.statLife==body.statLifeMax2 && body.Bottom.Y==floor*16 &&
                    (below ? underside && shots<=2 : shots==0),"clear diagonal from the lip or its reachable underside");
                // Use a detached order to verify the end message without
                // changing the live scan or simulating a player's movement.
                var blocked=Activator.CreateInstance(order.GetType(),true);
                Set(blocked,"Site",Get(order,"Site"));
                Set(blocked,"Gaps",Enum.Parse(Get(order,"Gaps").GetType(),"Occupied"));
                var message=(string)AccessTools.Method(crew.GetType(),"RemainingWork").Invoke(null,new[]{blocked,false});
                Require(message=="本次施工结束，有人正在经过待拆位置。","distinguish temporary occupation from an invalid shape");
            }
        }
    }
}
