using System;
using System.Linq;
using JueMingR.TerrariaHost.F5;
using JueMingR.TerrariaHost.Items;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.Localization;
using Terraria.UI.Chat;

namespace JueMingR.TerrariaHost.Processing
{
    // Render above the inventory, independently of F5 and feature activation.
    // Process only the last presented geometry. A press that started in the
    // grid keeps its tail even if the menu closes or the pointer slides out.
    internal sealed class GoblinPanel
    {
        private readonly HostProcessing host;
        private readonly ItemsRenderer renderer=new ItemsRenderer { ScaledTextOutline=true };
        private readonly UiTextMetrics metrics=new UiTextMetrics();
        private readonly Action paint;
        private readonly F5Element[] cells=new F5Element[Lang.prefix.Length];
        private readonly string[] labels=new string[Lang.prefix.Length];
        private readonly F5Size[] sizes=new F5Size[Lang.prefix.Length];
        private float widest,tallest,firstRow;
        private F5Element toggle;
        private F5Rect grid,bounds;
        private GameCulture language;
        private Matrix matrix;
        private Vector2 screen;
        private string price,unknown;
        private object names;
        private int skin,columns,rows,top,maxTop,rowHeight,armed=-1,hover=-1;
        private long session;
        private bool ready,leftWasDown,rightWasDown,leftTail,rightTail;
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
        internal bool Claims(Vector2 point) => Current && (grid.Contains(point.X,point.Y) || toggle.Rect.Contains(point.X,point.Y));
        internal void Process(bool active,Vector2 point,int wheel)
        {
            bool left=PlayerInput.MouseInfo.LeftButton==ButtonState.Pressed,right=PlayerInput.MouseInfo.RightButton==ButtonState.Pressed;
            hover=-1;ConsumeWheel=false;
            bool valid=active && Current && !PlayerInput.IgnoreMouseInterface;
            bool inGrid=valid && grid.Contains(point.X,point.Y);
            bool over=inGrid || valid && toggle.Rect.Contains(point.X,point.Y);
            if(!valid)armed=-1;
            if(inGrid && wheel!=0)
            {
                ConsumeWheel=true;armed=-1;
                top=Math.Max(0,Math.Min(maxTop,top-Math.Sign(wheel)*Math.Max(1,Math.Abs(wheel/120))));
            }
            if(over)
            {
                if(!inGrid)hover=0;
                else for(int id=1+top*columns;id<cells.Length && id<=columns*(top+rows);id++)
                    if(cells[id].Rect.Contains(point.X,point.Y+top*rowHeight)){hover=id;break;}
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
                    else host.Reforge.Targets.Toggle(armed);
                }
                armed=-1;leftTail=false;
            }
            if(!right)rightTail=false;
            leftWasDown=left;rightWasDown=right;
        }
        private bool CanClick(int id)
        {
            var settings=host.Settings[2];
            return id==0?host.Controls(2):id>0 && host.Available && settings.Loaded && !settings.Protected;
        }
        internal void Draw()
        {
            if(!Visible || !renderer.Refresh()){Close();return;}
            string quote=Main.reforgeItem==null || Main.reforgeItem.IsAir?null:ReforgeHooks.PriceText;
            var legacy=host.Reforge.Targets.Current.Names;
            bool catalog=skin!=renderer.Generation || !ReferenceEquals(language,Language.ActiveCulture);
            float first=Math.Max(330,Main.instance.invBottom+76);
            bool rebuild=catalog || !Current || first!=firstRow || (unknown!=null)!=(legacy.Count!=0);
            if(!ReferenceEquals(names,legacy))
            {
                names=legacy;
                unknown=legacy.Count==0?null:legacy.Count==1?"未识别的旧前缀："+legacy[0]:
                    "未识别的旧前缀共 "+legacy.Count+" 项，例如 "+legacy[0];
            }
            if(catalog)MeasureCatalog();
            if(rebuild || !SameQuote(price,quote))
            {
                if(!ready || catalog)top=0;
                session=host.Runtime.Generation;matrix=Main.UIScaleMatrix;screen=PlayerInput.OriginalScreenSize;
                price=quote;firstRow=first;
                ready=Layout(rebuild);
            }
            if(ready)renderer.Pass(matrix,bounds,paint);
        }
        // AlphaDarken changes color tags as the mouse text pulses. Only
        // actual glyph changes require the price to be measured again.
        private static bool SameQuote(string a,string b)
        {
            if(ReferenceEquals(a,b))return true;
            if(a==null || b==null || a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)
            {
                if(a[i]!=b[i])return false;
                if(a[i]=='[' && i+9<a.Length && a[i+1]=='c' && a[i+2]=='/' && a[i+9]==':')i+=8;
            }
            return true;
        }
        private F5Element Button(int id,F5Rect rect)
        {
            var size=sizes[id];
            float scale=Math.Min(.7f,Math.Min((rect.Width-8)/Math.Max(1,size.Width),(rect.Height-7)/Math.Max(1,size.Height)));
            size=new F5Size(size.Width*scale,size.Height*scale,size.OffsetX*scale,size.OffsetY*scale);
            return new F5Element(F5ElementKind.Button,rect,labels[id],size,scale,F5Command.None);
        }
        private void MeasureCatalog()
        {
#if DEBUG
            CatalogBuilds++;
#endif
            var font=FontAssets.MouseText.Value;
            labels[0]=HostProcessing.Names[2];sizes[0]=metrics.Measure(font,labels[0]);
            widest=tallest=0;
            var duplicates=Lang.prefix.Skip(1).GroupBy(p=>p.Value).Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
            for(int i=1;i<labels.Length;i++)
            {
                var label=Lang.prefix[i].Value;
                labels[i]=string.IsNullOrWhiteSpace(label)?"#"+i:duplicates.Contains(label)?label+" #"+i:label;
                sizes[i]=metrics.Measure(font,labels[i]);
                widest=Math.Max(widest,sizes[i].Width);tallest=Math.Max(tallest,sizes[i].Height);
            }
            language=Language.ActiveCulture;skin=renderer.Generation;
        }
        private bool Layout(bool rebuild)
        {
            // Native UI units: slot (50,270), hammer (120,310), trash x448.
            // A long localized price can exhaust the blue gap; move only the
            // switch below savings in that case, never cover a native control.
            float width=screen.X/matrix.M11,height=screen.Y/matrix.M22;
            float right=Math.Min(440,width-12),left=58;
            var font=FontAssets.MouseText.Value;
            float end=100+font.MeasureString(price==null?Lang.inter[20].Value:Lang.inter[46].Value+": ").X;
            if(price!=null)end+=ChatManager.GetStringSize(font,price,Vector2.One).X;
            float x=Math.Max(right-144,end+8),y=263;
            float first=firstRow;
            if(right-x<80){x=right-110;y=first;first+=30;}
            // Each roll may change the quote. Only a wrapped switch moves
            // the grid; a narrower gap on the same line affects just the switch.
            if(rebuild || toggle.Rect.X!=x || toggle.Rect.Y!=y)
            {
                toggle=Button(0,new F5Rect(x,y,right-x,28));
                if(armed==0)armed=-1;
                if(hover==0)hover=-1;
            }
            if(!rebuild && first==grid.Y)return true;
#if DEBUG
            LayoutBuilds++;
#endif
            armed=hover=-1;
            columns=Math.Max(1,(int)((right-left)/Math.Max(48,widest*.68f+12)));
            rowHeight=Math.Max(24,(int)Math.Ceiling(tallest*.7f)+9);
            int total=(cells.Length-2)/columns+1;
            int footer=unknown==null?0:22;
            rows=Math.Min(total,(int)((height-12-first-footer)/rowHeight));
            if(rows<1)return false;
            maxTop=total-rows;top=Math.Min(top,maxTop);
            grid=new F5Rect(left,first,right-left,rows*rowHeight+footer);
            float cell=(grid.Width-7)/columns;
            for(int i=1;i<cells.Length;i++)
                cells[i]=Button(i,new F5Rect(left+(i-1)%columns*cell,first+(i-1)/columns*rowHeight,cell-2,rowHeight-1));
            bounds=new F5Rect(left,y,right-left,grid.Bottom-y);
            return true;
        }
        private void Paint()
        {
            var current=host.Reforge.Targets.Current;
            renderer.Button(toggle,true,CanClick(0),!current.Enabled,hover==0,armed==0);
            renderer.Panel(grid);
            for(int id=1+top*columns;id<cells.Length && id<=columns*(top+rows);id++)
            {
                var e=cells[id];
                renderer.ItemButton(e.Rect.Offset(0,-top*rowHeight),CanClick(id),hover==id);
                var label=F5Layout.ButtonLabel(e,matrix.M22).Offset(0,-top*rowHeight);
                bool picked=current.Prefixes.Contains(id);
                renderer.Label(e,label.X-e.Rect.X,label.Y-e.Rect.Y,picked?Color.LightGreen:Color.White);
                if(picked)renderer.Divider(new F5Rect(e.Rect.X+6,e.Rect.Bottom-top*rowHeight-3,e.Rect.Width-12,2));
            }
            if(maxTop>0)
            {
                float track=rows*rowHeight,thumb=Math.Max(8,track*rows/(rows+maxTop));
                renderer.Divider(new F5Rect(grid.Right-5,grid.Y+(track-thumb)*top/maxTop,3,thumb));
            }
            if(unknown!=null)renderer.Text(unknown,new F5Rect(grid.X+3,grid.Bottom-22,grid.Width-6,22),Color.Gold);
        }
        internal void Close()
        {
            if(ready)renderer.Dispose();
            ready=OwnsPointer=false;armed=hover=-1;
        }
    }
}
