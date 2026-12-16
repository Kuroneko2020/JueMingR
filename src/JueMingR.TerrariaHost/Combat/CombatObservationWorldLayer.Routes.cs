using System;
using JueMingR.Platform.Combat;
using JueMingR.TerrariaHost.Guidance;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Combat
{
    internal sealed partial class CombatObservationWorldLayer
    {
        private int preparedRevision=-1;
        private struct Feather
        {
            internal Vector2 Point,Axis;
            internal float Opacity;
        }
        private readonly Feather[] arrows=new Feather[12];
        private static readonly Color[] bossHues={
            new Color(255,170,65),new Color(228,128,255),new Color(130,195,255),
            new Color(255,115,143),new Color(181,236,91),new Color(248,219,97)};
        private static readonly Color seaGlass=new Color(66,238,198);
        private static readonly Color shadow=new Color(26,21,45);
#if DEBUG
        internal int ProjectedRoutes {get;private set;}
        internal int ProjectedArrows {get;private set;}
        internal readonly bool[] ProjectedSlots=new bool[Main.maxNPCs];
        internal readonly int[] ProjectedEnd=new int[Main.maxNPCs];
#endif
        private void ProjectRoutes()
        {
#if DEBUG
            ProjectedArrows=ProjectedRoutes=0;Array.Clear(ProjectedSlots,0,ProjectedSlots.Length);Array.Clear(ProjectedEnd,0,ProjectedEnd.Length);
#endif
            var routes=host.Routes;
            if(preparedPath==null || !host.Path || routes.Revision!=preparedRevision)return;
            // Only a directly validated single-reader lease can be newer than
            // its roster (e.g. a repeated world entry with no production).
            if(routes.Shared)
            {
                var single=routes.CurrentSingle(host);
                if(ReferenceEquals(preparedPath,single.Path))ProjectRoute(single,1);
                return;
            }
            if(routes.Tick!=Main.GameUpdateCount)return;
            int available=strokes.Length-count;
            int perRoute=available/Math.Max(1,routes.Count);
            for(int i=0;i<routes.Count;i++)
            {
                var route=routes.Read(i);
                if(i==0 && !ReferenceEquals(preparedPath,route.Path))return;
                if(!routes.Published(route.Path))continue;
                // Every visible line gets a fair prefix. Crowding removes
                // glow and redundant samples before consuming the hard cap.
                strokeLimit=Math.Min(strokes.Length,count+perRoute);
                ProjectRoute(route,routes.Count);
            }
            strokeLimit=strokes.Length;
        }
        private void ProjectRoute(CombatDisplayRoute route,int lines)
        {
            var path=route.Path;
            if(!CombatSelection.Valid(path.Identity,host.Session) || Main.npc[path.Identity.Slot].life<=0)return;
            int first=(int)((long)Main.GameUpdateCount-path.SampleTick);
            if(first<0 || first>=route.Last)return;
            int start=count,arrowCount=0;
            var hue=route.Boss?bossHues[path.Identity.Slot%bossHues.Length]:seaGlass;
            var core=Color.Lerp(hue,Color.White,.74f);
            int room=strokeLimit-start;
            bool glow=lines<=8 && room>=480;
            int stride=room>=360?1:room>=180?2:room>=90?3:5;
            int period=route.Boss?18+path.Identity.Slot%3*3:30;
            float spacing=0;
            var from=Center(path,first);
            for(int i=first+1;i<=route.Last && count<strokeLimit;i++)
            {
                var point=path[i];
#if DEBUG
                ProjectedEnd[path.Identity.Slot]=i;
#endif
                if(point.NewSegment){from=Center(path,i);spacing=0;continue;}
                bool feather=(path.SampleTick+point.TickOffset)%period==0;
                if(!feather && i<route.Last && (i-first)%stride!=0)continue;
                var to=Center(path,i);
                var delta=to-from;
                float length=delta.Length();
                if(length<.25f)continue;
                if(!Finite(delta) || float.IsInfinity(length))break;
                var axis=delta/length;
                float t=(i-first)/(float)(route.Last-first);
                // Uncertainty changes brightness, never the presence of the
                // core stroke. Keep the near vane at a fixed distance from the
                // live body and later marks on absolute world-time milestones.
                float opacity=(1-.58f*t*t)*(.55f+.45f*route.Confidence);
                if(route.Tangent && i>route.TangentFrom)opacity*=.72f;
                spacing+=length;
                bool arrow=feather && spacing>=24 || spacing>=132 || arrowCount==0 && spacing>=(route.Tangent?5:22);
                var a=from;var b=to;
                from=to;
                if(!Clip(ref a,ref b))continue;
                var side=new Vector2(-axis.Y,axis.X);
                // MagicPixel strokes use a top-left origin. Offset each width
                // separately so the colored fringe stays centered at all zooms.
                if(glow)
                {
                    Ribbon(a,b,side,hue*(opacity*.11f),9);
                    Ribbon(a,b,side,hue*(opacity*.19f),6);
                }
                Ribbon(a,b,side,shadow*(opacity*.83f),4);
                Ribbon(a,b,side,hue*opacity,3);
                Ribbon(a,b,side,core*opacity,1.5f);
                if(arrow && arrowCount<arrows.Length && strokeLimit-count>20 && to.X>=0 && to.X<Main.screenWidth && to.Y>=0 && to.Y<Main.screenHeight)
                {
                    // A very slow coast may only span a few screen pixels.
                    // Set the vane back by its four-pixel tip so it cannot
                    // extend the already uncertain endpoint.
                    arrows[arrowCount++]=new Feather{Point=route.Tangent?to-axis*4:to,Axis=axis,
                        Opacity=route.Tangent?Math.Max(.62f,opacity):opacity};
                    spacing=0;
                }
            }
            // Overlay the vanes after the whole ribbon so a following
            // segment cannot erase the leading arrow tip.
            for(int i=0;i<arrowCount && strokeLimit-count>=18;i++)
            {
                var f=arrows[i];
                Arrow(f.Point,f.Axis,new Vector2(-f.Axis.Y,f.Axis.X),hue,core,f.Opacity);
            }
            // A stationary interval conveys a position but no direction.
            if(count==start && Finite(from) && from.X>=0 && from.X<Main.screenWidth && from.Y>=0 && from.Y<Main.screenHeight)
            {
                Ribbon(from-Vector2.UnitX*3,from+Vector2.UnitX*3,Vector2.UnitY,shadow*.8f,4);
                Ribbon(from-Vector2.UnitX*2,from+Vector2.UnitX*2,Vector2.UnitY,core*.8f,2);
            }
#if DEBUG
            ProjectedArrows+=arrowCount;
            if(count>start){ProjectedRoutes++;ProjectedSlots[path.Identity.Slot]=true;}
#endif
        }
        private Vector2 Center(NpcTrajectory path,int i)
        {
            var box=path[i].Bounds;
            return GuidanceWorldLayer.Project(new Vector2(box.CenterX,box.CenterY),zoom);
        }
        private void Ribbon(Vector2 a,Vector2 b,Vector2 side,Color color,float width)
        {
            var offset=side*(width*.5f);
            Add(a-offset,b-offset,color,width);
        }
        // Stepped arrowheads echo the game's two-pixel sprites. Keep
        // their tips on the actual projected tangent, including reverse gravity.
        private void Arrow(Vector2 at,Vector2 axis,Vector2 side,Color hue,Color core,float opacity)
        {
            for(int layer=0;layer<2;layer++)
            for(int i=0;i<4;i++)
            for(int sign=-1;sign<=1;sign+=2)
            {
                if(i==0 && sign<0)continue;
                var point=at+axis*(4-i*2)+side*(i*1.8f*sign);
                float size=layer==0?5:3;
                var corner=new Vector2((float)Math.Round(point.X),(float)Math.Round(point.Y))-new Vector2(size*.5f);
                Add(corner,corner+new Vector2(size,0),(layer==0?shadow:i==3?hue:core)*opacity,size);
            }
        }
    }
}
