using System;
using System.Linq;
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
        // No independent upper bank. Every stone used to climb or stand
        // must itself be removed, using the normal local order and hand.
        private static void ConstructionSupportRuns(object context,object host,object input,object actor,
            Player owner,Player body,Player other,Func<object> dispatch,Func<bool> following,Action tick)
        {
            var crew=Get(context,"Companions");
            var profile=(CompanionProfile)Get(actor,"Profile");
            var nav=Get(Get(actor,"Behavior"),"Navigator");
            var mobility=Get(actor,"Mobility");
            var hook=body.miscEquips[4]=new Item(ItemID.ThornHook);
            bool previous=Main.projHook[hook.shoot];
            Main.projHook[hook.shoot]=true;
            try
            {
                Run("single",new[]{100},false,1);
                Run("strip",Enumerable.Range(57,87).ToArray(),false,1);
                Run("on-top",Enumerable.Range(64,73).ToArray(),true,0);
                Run("separated",new[]{67,77,123,133},false,4);
            }
            finally
            {
                body.RemoveAllGrapplingHooks();
                Main.projHook[hook.shoot]=previous;
            }

            void Run(string name,int[] columns,bool fromAbove,int maxShots)
            {
                const int floor=110, row=87;
                Call(host,"ClearProjection");
                for (int x=42;x<155;x++)
                for (int y=45;y<119;y++)
                {
                    Main.tile[x,y]=new Tile();
                    if (y>=floor) NativeToolsChecks.Tile(x,y,TileID.Stone);
                }
                foreach (int x in columns) NativeToolsChecks.Tile(x,row,TileID.Stone);
                foreach (var slot in body.inventory) slot.TurnToAir();
                body.inventory[0].SetDefaults(ItemID.SolarFlarePickaxe);
                // The earlier lethal-cliff case deliberately leaves low
                // life. Start full so natural regeneration cannot conceal
                // damage or turn a no-damage comparison into a false alarm.
                body.statLife=body.statLifeMax2;
                body.immune=false;
                body.immuneTime=0;
                Require((bool)Call(crew,"SetBehavior",profile.Id,new CompanionBehavior {
                    Follow=false,AttackEnabled=false,HealthRecoveryEnabled=false,AutoTeleportEnabled=false
                }),"standby with no automatic teleport");
                body.Bottom=new Vector2(100*16+8,(fromAbove ? row : floor)*16);
                owner.Bottom=new Vector2(100*16+8,floor*16);
                other.Bottom=new Vector2(45*16,floor*16);
                foreach (var p in new[]{owner,body,other})
                {
                    p.velocity=Vector2.Zero;
                    p.fallStart=p.fallStart2=(int)(p.position.Y/16);
                }
                Call(nav,"ResetPosition");
                Call(mobility,"Reset",Get(actor,"Generation"));
                NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
                for (int i=0;i<3;i++) tick();
                Call(host,"ToggleRed");
                Call(host,"AcceptRedPointer",true,false,columns.First(),row,200,160);
                Call(host,"AcceptRedPointer",false,true,columns.Last(),floor-1,200,160);
                Call(host,"CommitRed");
                var order=dispatch();
                var job=Get(actor,"TaskWork");
                int ticks=0,shots=0,attached=0,first=0,top=0;
                bool live=false,held=false;
                int life=body.statLife;
                while (++ticks<=3600 && GetOptional(actor,"TaskWork")!=null)
                {
                    var before=body.Bottom;
                    long read=(long)(GetOptional(order,"Inspected") ?? 0L);
                    tick();
                    var projectile=(Projectile)GetOptional(mobility,"Hook");
                    bool active=projectile?.active==true;
                    if (active && !live) shots++;
                    live=active;
                    if (live && projectile.ai[0]==2 && !held) attached++;
                    held=live && projectile.ai[0]==2;
                    if (body.Bottom.Y==row*16 && body.velocity.Y==0) top++;
                    if (first==0 && columns.Any(x=>!Main.tile[x,row].active())) first=ticks;
                    Require((long)(GetOptional(order,"Inspected") ?? 0L)-read<=96 &&
                        Vector2.Distance(before,body.Bottom)<24 && !body.dead && !(bool)Get(actor,"Faulted"),
                        "bounded red scan and real continuous movement on "+name);
                }
                int left=columns.Count(x=>Main.tile[x,row].active());
                Console.WriteLine($"SUPPORT {name} first={first} ticks={ticks} shots={shots} attached={attached} top={top} left={left} feet={body.Bottom} life={life}/{body.statLife}");
                Require(first>0 && first<800 && shots<=maxShots && (fromAbove || attached>0) && top>0 &&
                    left==0 && (string)Get(job,"State")=="succeeded" && body.statLife==life && body.Bottom.Y==floor*16 &&
                    GetOptional(actor,"TaskTravel")==null && GetOptional(actor,"TaskWorldHand")==null && following(),
                    "reach, remove all supports and land before resuming follow on "+name);
                Require(((string)Call(crew,"ConstructionResult",profile)).Contains("整片红图已拆除"),
                    "completed order remains readable after the region retires");
            }
        }
    }
}
