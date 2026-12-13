using System;
using JueMingR.Platform.Combat;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Combat
{
    // A publication belongs to one completed-world sample. It never owns a
    // prediction engine or an attack demand. Its private dependencies survive
    // the shared producer advancing another head during the very same update.
    internal sealed class NpcDisplayForecast
    {
        internal readonly NpcTrajectory Path;
        internal readonly PredictionTerrain.CellLease Terrain;
        internal readonly int VisibleSteps;
        internal readonly float Confidence;
        private readonly int life,target,style;
        internal const int MaximumAge=12;
        private readonly Vector3[] twinClock;
        private Vector3 lastState;
        private readonly bool day,queen;
        private readonly HeadDependencies head;
        private long checkedTick=-1;
        private Vector2 playerPosition,playerVelocity;

        internal NpcDisplayForecast(NPC n,NpcTrajectory path,PredictionTerrain.CellLease terrain,int visible,float confidence,HeadDependencies dependencies=null,Vector3[] clocks=null)
        {
            Path=path;Terrain=terrain;VisibleSteps=Math.Min(path.Count-1,visible);Confidence=confidence;
            life=n.life;target=n.target;style=n.aiStyle;head=dependencies;
            lastState=new Vector3(n.ai[1],n.ai[2],n.ai[3]);twinClock=clocks;
            day=Main.dayTime;queen=HeadDependencies.QueenActive();
        }

        internal bool Current(long tick)
        {
            long age=tick-Path.SampleTick;
            if(age<0 || age>=VisibleSteps || age>MaximumAge || !CombatSelection.Valid(Path.Identity,Path.Identity.Session))return false;
            var n=Main.npc[Path.Identity.Slot];var point=Path[(int)age];
            bool twin=style==30 || style==31;
            // Charge thresholds and phase clocks can change before velocity.
            // Compare the actual modeled values, including transformation
            // clocks. Other readers cannot infer a new timer from the pose.
            var state=new Vector3(n.ai[1],n.ai[2],n.ai[3]);
            if(twinClock!=null ? state!=twinClock[(int)age] :
                (age==0 || checkedTick==tick || twin || n.boss || style==6 || style==37) && state!=lastState)return false;
            if(n.life<=0 || n.life!=life || n.target!=target || n.aiStyle!=style || n.ai[0]!=point.Phase ||
                twin && (day!=Main.dayTime || queen!=HeadDependencies.QueenActive()) ||
                n.wet!=point.Wet || n.noTileCollide!=point.NoTileCollide || n.width!=point.Bounds.Width || n.height!=point.Bounds.Height ||
                !(Vector2.DistanceSquared(n.position,new Vector2(point.Bounds.X,point.Bounds.Y))<=4f) ||
                !(Vector2.DistanceSquared(n.velocity,new Vector2(point.Vx,point.Vy))<=.01f))return false;
            bool repeated=checkedTick==tick;
            if(head!=null && !head.Current((int)age))return false;
            PredictionPlayerMotion player;
            if(!HostCombatObservation.TryDisplayPlayer(Path,out player))return false;
            if(Path.PlayerCondition.Kind!=PredictionPlayerConditionKind.None && Path.PlayerCondition.Alive)
            {
                var start=Path.PlayerCondition.Sample;
                var position=new Vector2(player.X,player.Y);var velocity=new Vector2(player.Vx,player.Vy);
                // A Wall hit or Tongue transition changes the Leech target's
                // motion premise before its next visible position correction.
                if(n.type==117 && (player.WallLife!=start.WallLife || player.WallGross!=start.WallGross || player.WallTongued!=start.WallTongued))return false;
                if(!HostCombatObservation.DisplayInputCurrent(start,player) ||
                    repeated && (position!=playerPosition || velocity!=playerVelocity) ||
                    !repeated && (Vector2.DistanceSquared(position,new Vector2(start.X+start.Vx*age,start.Y+start.Vy*age))>24*24 ||
                        Vector2.DistanceSquared(velocity,new Vector2(start.Vx,start.Vy))>9f))return false;
                playerPosition=position;playerVelocity=velocity;
            }
            if(!Terrain.DisplayCurrent(repeated))return false;
            lastState=state;checkedTick=tick;return true;
        }
    }

    // A head can depend on an active but unselectable peer (Solar), a Wall
    // health tier (leech), or the multiplayer proximity census. Store only
    // these observations, never a copy of all the moving segments.
    internal sealed class HeadDependencies
    {
        internal struct Neighbor
        {
            internal NpcIdentity Identity;
            internal Vector2 Position,Velocity;
            internal int Life,LifeMax;
        }
        internal readonly PredictionPlayers Players;
        internal readonly bool AnyCorrupt;
        internal readonly Neighbor[] Neighbors;
        private readonly int target,type;
        private readonly bool day,expert,good,sky,corrupt,crimson,desert,sandstorm;
        private readonly NpcIdentity child;

        internal HeadDependencies(NPC n,Player player,PredictionPlayers players,bool anyCorrupt,Neighbor[] neighbors,long session)
        {
            target=n.target;type=n.type;Players=players;AnyCorrupt=anyCorrupt;Neighbors=neighbors;
            day=Main.dayTime;expert=Main.expertMode;good=Main.getGoodWorld;sky=WorldGen.Skyblock.lowTiles;
            corrupt=player.ZoneCorrupt;crimson=player.ZoneCrimson;desert=player.ZoneUndergroundDesert;sandstorm=player.ZoneSandstorm;
            if(n.ai[0]>0 && n.ai[0]<Main.maxNPCs && Main.npc[(int)n.ai[0]]?.active==true)
                child=CombatSelection.Identity(Main.npc[(int)n.ai[0]],session);
        }

        // NPC.IsMechQueenUp repairs a stale global slot even on a read.
        internal static bool QueenActive()
        {
            int slot=NPC.mechQueen;
            return slot>=0 && slot<Main.maxNPCs && Main.npc[slot]?.active==true && Main.npc[slot].type==127;
        }

        internal bool Current(int age)
        {
            var player=Main.player[target];
            if(player==null || player.ZoneCorrupt!=corrupt || player.ZoneCrimson!=crimson ||
                player.ZoneUndergroundDesert!=desert || player.ZoneSandstorm!=sandstorm || Main.dayTime!=day ||
                Main.expertMode!=expert || Main.getGoodWorld!=good || WorldGen.Skyblock.lowTiles!=sky ||
                type==134 && QueenActive() || child.Token!=null && !CombatSelection.Valid(child,child.Session))return false;
            int seen=0;bool anyCorrupt=false;
            for(int i=0;i<Main.maxPlayers;i++)
            {
                var p=Main.player[i];if(p==null || !p.active)continue;
                if(seen>=Players.Count || Players.SlotAt(seen)!=i)return false;
                var area=Players[seen++];
                if(i!=target && Vector2.DistanceSquared(p.position,new Vector2(area.X,area.Y))>32*32)return false;
                anyCorrupt|=!p.dead && !p.ghost && (p.ZoneCorrupt || p.ZoneCrimson);
            }
            if(seen!=Players.Count || anyCorrupt!=AnyCorrupt)return false;
            if(type==117 && Main.wofNPCIndex!=(Neighbors.Length==0?-1:Neighbors[0].Identity.Slot))return false;
            if(type==412)
            {
                int peers=0;
                for(int i=0;i<Main.maxNPCs;i++)if(Main.npc[i]!=null && Main.npc[i].active && Main.npc[i].type==412)peers++;
                if(peers!=Neighbors.Length+1)return false;
            }
            foreach(var peer in Neighbors)
            {
                if(!CombatSelection.Valid(peer.Identity,peer.Identity.Session))return false;
                var npc=Main.npc[peer.Identity.Slot];
                if(type==117 ? npc.life!=peer.Life || npc.lifeMax!=peer.LifeMax :
                    Vector2.DistanceSquared(npc.position,peer.Position+age*peer.Velocity)>16*16 ||
                    Vector2.DistanceSquared(npc.velocity,peer.Velocity)>4)return false;
            }
            return true;
        }
    }
}
