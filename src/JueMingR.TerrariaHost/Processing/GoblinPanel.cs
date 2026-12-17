using System;
using System.Linq;
using JueMingR.Features.Processing;
using JueMingR.TerrariaHost.F5;
using JueMingR.TerrariaHost.Items;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.Localization;

namespace JueMingR.TerrariaHost.Processing
{
    // The toggle and the visible rows use exactly the last painted UI units.
    // Capture survives hiding/collapsing the grid, including a drag to the
    // hammer. No gesture on this panel asks the native button to reforge.
    internal sealed class GoblinPanel
    {
        private static readonly GoblinPrefixGroup[] Groups=GoblinPrefixGroup.All;
        private const int Columns=3;
        private readonly HostProcessing host;
        private readonly ItemsRenderer renderer=new ItemsRenderer { ScaledTextOutline=true };
        private readonly UiTextMetrics metrics=new UiTextMetrics();
        private readonly Action paint;
        private readonly F5Element[] cells=new F5Element[Lang.prefix.Length];
        private readonly string[] labels=new string[Lang.prefix.Length],tips=new string[Lang.prefix.Length];
        private readonly F5Size[] sizes=new F5Size[Lang.prefix.Length];
        private readonly int[] visible=new int[Lang.prefix.Length];
        private readonly bool[] expanded=new bool[Groups.Length];
        private readonly F5Rect[] folds=new F5Rect[Groups.Length];
        private readonly string[] foldLabels=new string[Groups.Length],foldTips=new string[Groups.Length];
        private int count,top,maxTop,rows,rowHeight,armed=-1,hover=-1;
        private F5Element toggle;
        private F5Rect grid,bounds;
        private GameCulture language;
        private Matrix matrix;
        private Vector2 screen;
        private ProcessingOptions selection;
        private string summary,unknown;
        private int skin;
        private long session;
        private bool ready,showGrid,measured,dirty,leftWasDown,rightWasDown,leftTail,rightTail;
        internal bool OwnsPointer {get;private set;}
        internal bool ConsumeLeft {get;private set;}
        internal bool ConsumeRight {get;private set;}
        internal bool ConsumeWheel {get;private set;}
#if DEBUG
        internal int LayoutBuilds,CatalogBuilds;
#endif
        internal GoblinPanel(HostProcessing host){this.host=host;paint=Paint;}
        private bool Visible => Main.playerInventory && Main.InReforgeMenu && !Main.InGuideCraftMenu &&
            Main.npcShop==0 && host.Player!=null && host.Player.chest==-1 && host.Player.talkNPC>=0 && !Main.mapFullscreen && !Main.inFancyUI;
        private bool Current => ready && Visible && host.Runtime.Generation==session && Main.UIScaleMatrix==matrix &&
            screen==PlayerInput.OriginalScreenSize && ReferenceEquals(language,Language.ActiveCulture) && renderer.ResourcesCurrent;
        private bool InGrid(Vector2 point) => showGrid && host.Settings[2].Selection.Enabled && grid.Contains(point.X,point.Y);
        internal bool Claims(Vector2 point) => Current && (InGrid(point) || toggle.Rect.Contains(point.X,point.Y));

        internal void Process(bool active,Vector2 point,int wheel)
        {
            bool left=PlayerInput.MouseInfo.LeftButton==ButtonState.Pressed,right=PlayerInput.MouseInfo.RightButton==ButtonState.Pressed;
            hover=-1;ConsumeWheel=false;
            bool valid=active && Current && !PlayerInput.IgnoreMouseInterface;
            bool inGrid=valid && InGrid(point);
            bool over=inGrid || valid && toggle.Rect.Contains(point.X,point.Y);
            if(!valid || armed>0 && !host.Settings[2].Selection.Enabled)armed=-1;
            if(inGrid && wheel!=0)
            {
                ConsumeWheel=true;armed=-1;
                int next=Math.Max(0,Math.Min(maxTop,top-Math.Sign(wheel)*Math.Max(1,Math.Abs(wheel/120))));
                if(next!=top){top=next;dirty=true;}
            }
            if(over)
            {
                if(!inGrid)hover=0;
                else if(!dirty)hover=Hit(point);
                if(left && !leftWasDown){leftTail=true;armed=CanClick(hover)?hover:-1;host.Input.ClaimUiMousePress(256);}
                if(right && !rightWasDown){rightTail=true;host.Input.ClaimUiMousePress(257);}
            }
            OwnsPointer=over || leftTail || rightTail;
            ConsumeLeft=leftTail;ConsumeRight=rightTail;
            if(!left)
            {
                if(armed>=0 && armed==hover && CanClick(armed))
                {
                    if(armed==0)host.Set(2,!host.Settings[2].Value.Enabled);
                    else if(armed<cells.Length)host.Reforge.Targets.Toggle(armed);
                    else
                    {
                        int group=armed-cells.Length;
                        expanded[group]=!expanded[group];
                        selection=null;
                        // Reveal the newly opened section, including its heading
                        // when there are more entries than the viewport can fit.
                        if(expanded[group])top=Math.Max(top,Math.Min(Start(group),Start(group+1)-rows));
                        dirty=true;
                    }
                }
                armed=-1;leftTail=false;
            }
            if(!right)rightTail=false;
            leftWasDown=left;rightWasDown=right;
        }
        private int Hit(Vector2 point)
        {
            for(int i=0;i<count;i++)
            {
                int id=visible[i];
                if(cells[id].Rect.Contains(point.X,point.Y))return id;
            }
            for(int i=0;i<folds.Length;i++)if(folds[i].Contains(point.X,point.Y))return cells.Length+i;
            return -1;
        }
        private bool CanClick(int id)
        {
            var settings=host.Settings[2];
            return id==0?host.Controls(2):id>0 && host.Available && settings.Loaded && !settings.Protected;
        }
        internal void Draw()
        {
            if(!Visible || !renderer.Refresh()){Close();return;}
            var current=host.Settings[2].Selection;
            if(current.Enabled)current=host.Reforge.Targets.Current;
            bool newFont=skin!=renderer.Generation || !ReferenceEquals(language,Language.ActiveCulture);
            bool rebuild=newFont || !Current || showGrid!=current.Enabled || dirty;
            if(newFont)
            {
                language=Language.ActiveCulture;skin=renderer.Generation;measured=false;
                labels[0]=HostProcessing.Names[2];
                sizes[0]=metrics.Measure(FontAssets.MouseText.Value,labels[0]);
            }
            if(showGrid && (!current.Enabled || session!=host.Runtime.Generation))
            {
                top=0;Array.Clear(expanded,0,expanded.Length);selection=null;
            }
            if(current.Enabled && !measured)MeasureCatalog();
            if(rebuild || !ReferenceEquals(selection,current))
            {
                bool hadLegacy=unknown!=null;
                showGrid=current.Enabled;
                if(!showGrid)unknown=null;
                else if(!ReferenceEquals(selection,current))Summarize(current);
                selection=current;
                if(rebuild || hadLegacy!=(unknown!=null))
                {
                    session=host.Runtime.Generation;matrix=Main.UIScaleMatrix;screen=PlayerInput.OriginalScreenSize;
                    armed=hover=-1;dirty=false;
                    Layout();ready=true;
                }
            }
            renderer.Pass(matrix,bounds,paint);
        }

        private void MeasureCatalog()
        {
#if DEBUG
            CatalogBuilds++;
#endif
            // Same native names can describe different effects. The group and
            // hover line disambiguate across groups. The two Legendary entries
            // share a row, so name their weapon families on the buttons too.
            foreach(var group in Groups)
            foreach(var option in group.Options)
            {
                int id=option.Id;
                string name=Lang.prefix[id].Value;
                labels[id]=name+(id==81?"·剑鞭":id==84?"·泰拉":"");
                tips[id]=name+"  "+option.Effect;
                sizes[id]=metrics.Measure(FontAssets.MouseText.Value,labels[id]);
            }
            measured=true;
        }
        private void Summarize(ProcessingOptions current)
        {
            var legacy=current.Names;
            unknown=legacy.Count==0?null:legacy.Count==1?"未识别的旧前缀："+legacy[0]:
                "未识别的旧前缀共 "+legacy.Count+" 项，例如 "+legacy[0];
            int hidden=0;
            for(int i=0;i<Groups.Length;i++)
            {
                var group=Groups[i];int picked=0;
                if(!expanded[i])
                    for(int j=group.Featured;j<group.Options.Length;j++)
                        if(current.Prefixes.Contains(group.Options[j].Id))picked++;
                hidden+=picked;
                foldLabels[i]=expanded[i]?"收起":picked==0?"更多":"更多·"+picked;
                foldTips[i]=expanded[i]?"收起后仍保留所有已选前缀":picked==0?"展开"+group.Title+"的其余前缀":
                    "展开"+group.Title+"的其余前缀，其中已选 "+picked+" 项";
            }
            summary="已选 "+current.Prefixes.Count+" 项"+(hidden>0?"，其中 "+hidden+" 项已折叠":"")+"   按住锤子重铸，松手即停";
        }
        private F5Element Button(int id,F5Rect rect)
        {
            var size=sizes[id];
            float scale=Math.Min(.8f,Math.Min((rect.Width-16)/Math.Max(1,size.Width),(rect.Height-7)/Math.Max(1,size.Height)));
            size=new F5Size(size.Width*scale,size.Height*scale,size.OffsetX*scale,size.OffsetY*scale);
            return new F5Element(F5ElementKind.Button,rect,labels[id],size,scale,F5Command.None);
        }
        private int Entries(int i) => expanded[i]?Groups[i].Options.Length:Groups[i].Featured;
        private int Start(int group)
        {
            int row=0;
            for(int i=0;i<group;i++)row+=(Entries(i)+Columns-1)/Columns;
            return row;
        }
        private void Layout()
        {
#if DEBUG
            LayoutBuilds++;
#endif
            // Slot x50 y270, native hammer hit area ends at y325. Keep both
            // the switch and the rows below it, independent of the quote.
            var rect=new F5Rect(50,329,(float)Math.Ceiling(sizes[0].Width*.8f)+20,28);
            toggle=Button(0,rect);bounds=rect;
            count=0;grid=default;
            Array.Clear(cells,0,cells.Length);Array.Clear(folds,0,folds.Length);
            if(!showGrid)return;
            int total=Start(Groups.Length),footer=unknown==null?26:44;
            float y=rect.Bottom+4;
            // Seven compact rows fit the native 600-unit viewport. Keep row
            // pitch fixed across folds and spend extra vertical room on gaps.
            int available=(int)(screen.Y/matrix.M22-y-12-footer);
            rowHeight=Math.Max(28,Math.Min(34,available/7));
            rows=Math.Min(total,Math.Max(1,available/rowHeight));
            maxTop=total-rows;top=Math.Min(top,maxTop);
            grid=new F5Rect(rect.X,y,390,rows*rowHeight+footer+6);
            bounds=new F5Rect(rect.X,rect.Y,grid.Width,grid.Bottom-rect.Y);
            for(int i=0;i<Groups.Length;i++)
            {
                // Repeat the heading on the first visible line of a section,
                // so scrolling through a long section never loses its owner.
                int first=Start(i)-top;
                if(first>=rows || Start(i+1)<=top)continue;
                folds[i]=new F5Rect(grid.Right-66,y+5+Math.Max(0,first)*rowHeight,58,rowHeight-2);
                for(int j=0;j<Entries(i);j++)
                {
                    int row=first+j/Columns;
                    if(row<0 || row>=rows)continue;
                    int id=Groups[i].Options[j].Id;
                    visible[count++]=id;
                    cells[id]=Button(id,new F5Rect(grid.X+79+j%Columns*80,y+5+row*rowHeight,76,rowHeight-2));
                }
            }
        }
        private void Paint()
        {
            renderer.Button(toggle,true,CanClick(0),!showGrid,hover==0,armed==0);
            if(!showGrid)return;
            renderer.Panel(grid);
            for(int i=0;i<Groups.Length;i++)
            {
                var fold=folds[i];
                if(fold.Width==0)continue;
                renderer.Text(Groups[i].Title,new F5Rect(grid.X+9,fold.Y,68,fold.Height),Color.LightSkyBlue,.78f);
                var text=foldLabels[i].Length==2?fold.Offset(10,0):fold;
                renderer.Text(foldLabels[i],text,hover==cells.Length+i?Color.White:Color.Wheat,.76f);
            }
            for(int j=0;j<count;j++)
            {
                int id=visible[j];
                bool picked=selection.Prefixes.Contains(id);
                renderer.Button(cells[id],picked,CanClick(id),false,hover==id,armed==id);
                if(picked)renderer.Selection(cells[id].Rect.Offset(2,-2));
            }
            float bottom=grid.Y+6+rows*rowHeight;
            if(maxTop>0)
            {
                float track=rows*rowHeight,thumb=Math.Max(8,track*rows/(rows+maxTop));
                renderer.Divider(new F5Rect(grid.Right-5,grid.Y+5+(track-thumb)*top/maxTop,3,thumb));
            }
            renderer.Divider(new F5Rect(grid.X+9,bottom,grid.Width-18,1));
            string note=hover>=cells.Length?foldTips[hover-cells.Length]:hover>0?tips[hover]:summary;
            renderer.Text(note,new F5Rect(grid.X+9,bottom+1,grid.Width-18,24),Color.White);
            if(unknown!=null)renderer.Text(unknown,new F5Rect(grid.X+9,grid.Bottom-22,grid.Width-18,20),Color.Gold);
        }
        internal void Close()
        {
            if(ready)renderer.Dispose();
            if(showGrid){Array.Clear(expanded,0,expanded.Length);top=0;}
            ready=showGrid=OwnsPointer=false;selection=null;armed=hover=-1;
        }
    }
}
