using System;
using JueMingR.Features.Blueprint;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        // One active work page, not a second world-match cache. A slot is
        // either available for inspection, awaiting a nearby change, or off
        // this pass. Only PlanConstructionCell can authorize actual work.
        private sealed class BuildFrontier
        {
            private readonly int left, top, width, height, columns;
            private readonly int[] slots;
            private readonly byte[] pending, passable;
            private readonly bool[] waiting, solid;
            private int open;
            private readonly bool backfill;
            internal bool MultiCourseFill => backfill && height>1 && width>1;
            private int occupied = -1;

            // Keep the 64x64 core / 100x100 halo read budgets. A short
            // panorama can share one hand frontier across storage seams.
            internal static int PageWidth(BlueprintWork state)
            {
                int rows = Math.Min(64,state.View.Height);
                return Math.Min(96,Math.Min(4096/rows,10000/(rows+36)-36));
            }

            internal BuildFrontier(BlueprintWork state)
            {
                left = state.PageX;
                top = state.PageY;
                width = Math.Min(PageWidth(state),state.View.Width-left);
                height = Math.Min(64,state.View.Height-top);
                columns = (width+7)/8;
                slots = new int[width*height];
                pending = new byte[columns*((height+7)/8)];
                passable = new byte[pending.Length];
                waiting = new bool[slots.Length];
                solid = new bool[slots.Length];

                for (int i=0;i<state.Cells.Length;i++)
                {
                    var cell = state.Cells[i];
                    int x = cell.X-left, y = cell.Y-top;
                    slots[y*width+x] = i+1;
                    pending[Bin(x,y)]++;
                    solid[y*width+x] = (cell.Layers & CaptureLayer.Tile)!=0 &&
                        cell.TileType<Main.tileSolid.Length && Main.tileSolid[cell.TileType] && !Main.tileSolidTop[cell.TileType];
                    if (!solid[y*width+x]) { passable[Bin(x,y)]++; open++; }
                }
                backfill = open==0;
            }

            private int Bin(int x,int y) => y/8*columns+x/8;

            // The page owns the remaining work. A station estimate must
            // neither wake a rejected slot nor advance the page.
            internal bool PendingLike(BlueprintWork state,WorldUse work,int x,int y)
            {
                int i=x-state.X-left, j=y-state.Y-top;
                if ((uint)i>=width || (uint)j>=height) return false;
                int slot=slots[j*width+i];
                if (slot<=0) return false;
                ref readonly var cell=ref state.Cells[slot-1];
                var tile=Main.tile[x,y];
                if (work.Operation=="place_wall")
                    return (cell.Layers&CaptureLayer.Wall)!=0 && cell.WallType==work.Selected.createWall && tile.wall==0;
                return (cell.Layers&CaptureLayer.Tile)!=0 && cell.TileType==work.Selected.createTile &&
                    (cell.ObjectId==0 || Main.tileSolidTop[cell.TileType]) && !tile.active();
            }

            internal void Defer(CaptureCell cell,ConstructionGap gap)
            {
                int offset = (cell.Y-top)*width+cell.X-left;
                if (gap == ConstructionGap.Support || gap == ConstructionGap.Shape || gap == ConstructionGap.Occupied)
                    waiting[offset] = true;
                if (gap == ConstructionGap.Occupied) occupied = offset;
            }

            private void Wake(int offset)
            {
                if (!waiting[offset] || slots[offset] >= 0) return;
                waiting[offset] = false;
                if (!solid[offset]) { passable[Bin(offset%width,offset/width)]++; open++; }
                slots[offset] = -slots[offset];
                pending[Bin(offset%width,offset/width)]++;
            }

            // New material can unlock previously unsupported neighbours in
            // either direction. Keep the current cell selected for its other
            // layers and native hammer cycle. Unrelated failures stay asleep.
            internal void Changed(BlueprintWork state)
            {
                var work = state.Work;
                var area = work.Placement ?? new Rectangle(work.Point.X,work.Point.Y,1,1);
                int x0 = state.X+left, y0 = state.Y+top;
                for (int y=Math.Max(0,area.Top-y0-1);y<Math.Min(height,area.Bottom-y0+1);y++)
                    for (int x=Math.Max(0,area.Left-x0-1);x<Math.Min(width,area.Right-x0+1);x++)
                        if (Math.Abs(slots[y*width+x]) != state.Index+1) Wake(y*width+x);
                if (occupied >= 0)
                {
                    Wake(occupied);
                    occupied = -1;
                }
            }

            // Rank immutable source coordinates only. Each bin contains at
            // most 8x8 offsets. Distant bins cannot outrank a local hand.
            // A solid fill has no internal work aisle: finish the deep face
            // in reachable courses before sealing the way back to the bank.
            internal int Take(BlueprintWork state,Player body,int rx,int ry)
            {
                int x0 = state.X+left, y0 = state.Y+top;
                int cx = (int)(body.Center.X/16)-x0, cy = (int)(body.Center.Y/16)-y0;
                int xmin = body.Hitbox.Left/16-x0-rx, xmax = (body.Hitbox.Right-1)/16-x0+rx;
                int ymin = body.Hitbox.Top/16-y0-ry, ymax = (body.Hitbox.Bottom-1)/16-y0+ry;
                // Once an upper surface closes, the next hole is reachable
                // only below the feet. Body height adds upward reach, never
                // downward reach. Boarding a mount must not move the seam.
                int course = Math.Max(1,ry);
                int side = state.Order.Side, best = -1, bestCost = int.MaxValue;
                int Cost(int x,int y)
                {
                    int deep = side < 0 ? width-1-x : x;
                    if (backfill) return ((height-1-y)/course*width+deep)*height+height-1-y;
                    int dx = Math.Max(0,Math.Max(xmin-x,x-xmax));
                    int dy = Math.Max(0,Math.Max(ymin-y,y-ymax));
                    int band = open>0 ? 0 : (height-1-y)/course;
                    return (band*256+dx+dy)*1024 + Math.Abs(cx-x)+Math.Abs(cy-y);
                }
                // Start at the nearest lower bound. A bin may have only
                // one remaining corner, so verify every other bin able
                // to beat the best actual slot, including continuity bonuses.
                const int platform=8, sameMaterial=16;
                int LowerBound(int k)
                {
                    int x=k%columns*8, y=k/columns*8;
                    int endX=Math.Min(width-1,x+7), endY=Math.Min(height-1,y+7);
                    if (backfill) return Cost(side<0 ? endX : x,endY);
                    // Solid structures advance one reachable course at a time.
                    // In a bin spanning courses only the lowest can win.
                    if (open==0) y=Math.Max(y,height-((height-1-endY)/course+1)*course);
                    int nearestX=Math.Min(endX,Math.Max(cx,x));
                    int nearestY=Math.Min(endY,Math.Max(cy,y));
                    return Cost(nearestX,nearestY)-platform-sameMaterial;
                }
                void Consider(int bin)
                {
                    int bx=bin%columns*8, by=bin/columns*8;
                    for (int y=Math.Min(height,by+8)-1;y>=by;y--)
                        for (int x=bx;x<Math.Min(width,bx+8);x++)
                        {
                            int slot=y*width+x;
                            if (slots[slot]<=0 || open>0 && solid[slot]) continue;
                            int cost=Cost(x,y);
                            if (!backfill)
                            {
                                ref readonly var cell=ref state.Cells[slots[slot]-1];
                                if (solid[slot])
                                {
                                    int deep = side < 0 ? width-1-x : x;
                                    // Leave near-side seals until after the other
                                    // work in reach. A roof and floor may be
                                    // several separate trips in the same column.
                                    cost += 128+deep+height-1-y;
                                    if ((x-cx)*side >= 0) cost += 512;
                                }
                                if (cell.TileType<Main.tileSolidTop.Length && Main.tileSolidTop[cell.TileType]) cost-=platform;
                                if (state.MaterialType>0 && body.HeldItem.type==state.MaterialType &&
                                    (body.HeldItem.createTile==cell.TileType && (cell.Layers & CaptureLayer.Tile)!=0 ||
                                     body.HeldItem.createWall==cell.WallType && cell.WallType!=0)) cost-=sameMaterial;
                            }
                            if (cost<bestCost) { bestCost=cost;best=slot; }
                        }
                }
                var candidates = open>0 ? passable : pending;
                int first=-1, lower=int.MaxValue;
                for (int k=0;k<pending.Length;k++)
                {
                    if (candidates[k]==0) continue;
                    int cost=LowerBound(k);
                    if (cost<lower) { lower=cost;first=k; }
                }
                if (first<0) return -1;
                Consider(first);
                for (int k=0;k<pending.Length;k++)
                    if (k!=first && candidates[k]>0 && LowerBound(k)<bestCost) Consider(k);
                if (!solid[best]) { passable[Bin(best%width,best/width)]--; open--; }
                pending[Bin(best%width,best/width)]--;
                slots[best]=-slots[best];
                return -slots[best]-1;
            }
        }
    }
}
