using System;
using JueMingR.Platform.Combat;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Combat
{
    // One record per requested display slot. No samples from speculative
    // prediction, player input, repeated Draw or the before-NPC phase.
    internal struct CombatDisplayMotion
    {
        private long tick;
        private int style,life,target,width,height,direction,consistent;
        private float phase;
        private Vector2 position,velocity;
        private bool moving,hadFuture,noTileCollide,noGravity;
        private long decisionTick,decisionSample;
        private FlightCondition decision;

        internal void Observe(NPC npc,long now)
        {
            bool fresh=life==0;
            bool same=life==npc.life && style==npc.aiStyle && target==npc.target &&
                width==npc.width && height==npc.height && phase==npc.ai[0] && direction==npc.direction &&
                noTileCollide==npc.noTileCollide && noGravity==npc.noGravity &&
                !npc.justHit && !npc.wet && !npc.collideX;
            if(now==tick && same && position==npc.position && velocity==npc.velocity)return;
            // Only a true next-world observation can corroborate a walk or
            // coast. A remote pose correction never counts as displacement.
            bool step=now==tick+1 && same && Vector2.DistanceSquared(npc.position-position,npc.velocity)<.25f &&
                Vector2.DistanceSquared(velocity,npc.velocity)<.04f && Vector2.Dot(velocity,npc.velocity)>0;
            consistent=step?Math.Min(consistent+1,8):0;
            if(!step){decisionTick=-1;decision=default(FlightCondition);}
            moving=fresh || now==tick+1 && same && velocity==npc.velocity &&
                (step || position==npc.position) && hadFuture;
            tick=now;style=npc.aiStyle;life=npc.life;target=npc.target;phase=npc.ai[0];
            width=npc.width;height=npc.height;direction=npc.direction;
            noTileCollide=npc.noTileCollide;noGravity=npc.noGravity;
            position=npc.position;velocity=npc.velocity;hadFuture=false;
        }

        // Ground fallback still simulates acceleration, terrain and obstacles.
        // Expose only its uninterrupted horizontal prefix, never increase the
        // action quality or extrapolate past a missing/paused model step.
        internal void Present(ref CombatDisplayRoute route)
        {
            var path=route.Path;
            // Commit after the direction guard: a successfully drawn velocity
            // vector permits a fresh check next tick, not a lease on old points.
            // Real terminals and unverified gaps do not carry this evidence.
            // A near-only free-motion forecast marks its fallback strategy
            // UnsupportedMechanism. That is not a physical termination.
            hadFuture=path!=null && route.Last>tick-path.SampleTick &&
                (path.Stop==PredictionStop.None || path.Strategy==PredictionStrategy.SegmentedTrend &&
                    path.Stop==PredictionStop.UnsupportedMechanism);
            if(path==null || consistent<2 || style!=3 || velocity.Y!=0 || velocity.X*direction<=0 ||
                path.Quality!=PredictionQuality.LimitedObservation && path.Quality!=PredictionQuality.ObservedTrend)return;
            int age=(int)(tick-path.SampleTick);
            var start=path[age];
            int last=age;
            for(int i=age+1;i<path.Count && i<=age+60;i++)
            {
                var point=path[i];
                if(point.NewSegment || point.Wet || point.Phase!=phase || point.NoTileCollide ||
                    point.Vy!=0 || Math.Abs(point.Bounds.Y-start.Bounds.Y)>.5f ||
                    point.Vx*direction<=0 || Math.Abs(point.Vx-velocity.X)>.3f ||
                    Math.Abs(point.Bounds.X-start.Bounds.X)>56)break;
                last=i;
            }
            if(last<=route.Last)return;
            route.Last=last;
            route.Confidence=.6f;
        }

        // Before a new motor choice the existing curve is still authoritative.
        // A faint tangent may bridge only the undecided suffix. Its endpoint
        // advances with real updates. No random roll, future AI or attack cache.
        internal int CoastSteps(NPC npc,CombatDisplayRoute route,FlightCondition flight)
        {
            if(consistent<2 || Main.netMode==1 || npc.collideY || velocity.LengthSquared()<.04f ||
                velocity.LengthSquared()>16 || !(style==64 || style==65 || style==115 && npc.ai[2]==0))return 0;
            int remaining=route.Path==null?0:(int)(route.Path.SampleTick+route.Last-tick);
            if(remaining>=12 || npc.localAI[0]!=remaining+1)return 0;
            if(route.Path==null)
            {
                // The zero-step boundary must have been observed as an actual
                // random stop one update earlier. A missing source alone cannot
                // authorize a bridge through terrain or an unknown dependency.
                if(tick!=decisionTick || !decision.Current(npc,tick-decisionSample))return 0;
                flight=decision;
            }
            else
            {
                if(route.Path.Stop!=PredictionStop.RandomDecision)return 0;
                if(remaining==1){decisionTick=tick+1;decisionSample=route.Path.SampleTick;decision=flight;}
            }
            // A potential avoidance pulse shortens only the uncertain tail.
            // Do not erase the still-observed motion before that pulse.
            int horizon=flight.ClearForCoast(npc)?12:Math.Min(12,Math.Max(0,(int)npc.localAI[1]));
            // At 59/60 (or slower) smoothing, an unknown goal up to 3 px/tick
            // and a measured speed <=4 produce <10 px drift over 12 updates.
            return Math.Max(0,horizon-remaining);
        }

        // Under action pressure show a short velocity vector for a continuing
        // free mover. A first observation or a one-frame correction
        // may repeat the same pose and velocity. Do not reuse the old path.
        internal int DirectionSteps(NPC npc)
        {
            if(!moving || !npc.active || npc.life<=0 || !npc.noGravity || npc.collideY || npc.collideX || npc.justHit || npc.wet || FlightCondition.Modeled(npc) ||
                velocity.LengthSquared()<.25f || velocity.LengthSquared()>256)return 0;
            return Math.Min(8,(int)(32/velocity.Length()));
        }

        // This is the same light presentation guard for both kinds of tangent.
        // One swept box, never a per-step terrain simulation or a world scan.
        internal static bool Clear(NPC npc,Vector2 from,Vector2 delta)
        {
            if(npc.noTileCollide)return true;
            int left=(int)Math.Floor((from.X+Math.Min(0,delta.X))/16);
            int right=(int)Math.Ceiling((from.X+npc.width+Math.Max(0,delta.X))/16);
            int top=(int)Math.Floor((from.Y+Math.Min(0,delta.Y))/16);
            int bottom=(int)Math.Ceiling((from.Y+npc.height+Math.Max(0,delta.Y))/16);
            if((right-left)*(bottom-top)>64 || !WorldTileKnowledge.RegionKnown(left,top,right,bottom))return false;
            for(int x=left;x<right;x++)for(int y=top;y<bottom;y++)
            {
                var tile=Main.tile[x,y];
                if(tile==null || tile.liquid!=0 || tile.active() && !tile.inActive() &&
                    (Main.tileSolid[tile.type] || Main.tileSolidTop[tile.type]))return false;
            }
            return true;
        }
    }
}
