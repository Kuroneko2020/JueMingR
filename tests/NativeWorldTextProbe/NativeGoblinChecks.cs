using System;
using System.IO;
using System.Linq;
using JueMingR.Features.Processing;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameInput;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeGoblinChecks
    {
        internal static void Run(object context,ProbeGraphics graphics,string output,ProcessingSettings settings)
        {
            var shell=Get(context,"Shell");var panel=Get(shell,"goblin");var input=Get(context,"Input");
            var item=Main.reforgeItem;Main.reforgeItem=new Item();
            long money=NativeReforgeChecks.Total(Main.LocalPlayer);
            NativeProcessingUiChecks.Save(settings,new ProcessingOptions());
            Action draw=()=>{Call(Main.instance,"DrawInventory");Call(panel,"Draw");};
            Action poll=()=>NativeQuickItemChecks.Until(()=>{settings.Poll();return !settings.Busy;});
            foreach(var size in new[]{new[]{1440,900,150},new[]{995,807,120},new[]{898,793,100}})
            {
                Main.screenWidth=size[0];Main.screenHeight=size[1];PlayerInput.CacheOriginalScreenDimensions();Main.UIScale=size[2]/100f;
                Require(Math.Abs(Main.UIScale-size[2]/100f)<.001f && Main.UIScaleMatrix.M11==Main.UIScale,"actual UI scale "+size[2]);
                NativeReforgeChecks.Sample(input,false,40,120);Main.mouseX=40;Main.mouseY=120;
                graphics.Image(Path.Combine(output,"processing-goblin-"+size[0]+".png"),draw,Main.UIScaleMatrix,size[0],size[1]);
                Require((bool)Get(panel,"ready"),"goblin panel exists with empty slot, closed F5 and disabled automation");
                var cells=(Array)Get(panel,"cells");
                Require(cells.Length==98 && (string)Get(cells.GetValue(56),"Text")!="虚弱" && !Equals(Get(cells.GetValue(56),"Text"),Get(cells.GetValue(93),"Text")),"all 97 prefixes use distinct labels for both Weak IDs");
                int builds=(int)Get(panel,"LayoutBuilds");
                graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                Require(builds==(int)Get(panel,"LayoutBuilds"),"idle inventory draw reuses measured cells");
                if(size[0]!=1440)continue;
                Action<Vector2,bool,int> step=(point,left,wheel)=>
                {
                    NativeToolsUiChecks.UiFrame(context,point*Main.UIScale,left,new Microsoft.Xna.Framework.Input.Keys[0],wheel);
                    Require(!Main.mouseLeft && PlayerInput.ScrollWheelDeltaForUI==0 && PlayerInput.ScrollWheelDelta==0,"shell consumes grid gestures before vanilla use");
                    Require((bool)Get(panel,"OwnsPointer") && (!left || (bool)Get(panel,"ConsumeLeft")) && (wheel==0 || (bool)Get(panel,"ConsumeWheel")),"grid input has one owner");
                };
                Action<int> click=id=>
                {
                    var rect=Get(id==0?Get(panel,"toggle"):cells.GetValue(id),"Rect");
                    var point=new Vector2((float)Get(rect,"X")+6,(float)Get(rect,"Y")+6-(id==0?0:(int)Get(panel,"top")*(int)Get(panel,"rowHeight")));
                    step(point,false,0);step(point,true,0);step(point,false,0);
                };
                click(0);poll();Require(settings.Value.Enabled,"blue toggle controls the same preference");
                click(1);click(2);click(1);
                var grid=Get(panel,"grid");
                step(new Vector2((float)Get(grid,"X")+8,(float)Get(grid,"Y")+8),false,-24000);
                click(97);poll();
                Require(settings.Ready && settings.Value.Prefixes.OrderBy(i=>i).SequenceEqual(new[]{2,97}) && NativeReforgeChecks.Total(Main.LocalPlayer)==money,"rapid grid selection and scrolling to last prefix cannot pay");
                Main.reforgeItem=item;
                graphics.Image(Path.Combine(output,"processing-goblin-selected.png"),draw,Main.UIScaleMatrix,size[0],size[1]);
                // Drag from the grid over a valid hammer. Neither the native
                // payment seam nor the held-repeat path may acquire this click.
                var start=new Vector2((float)Get(grid,"X")+12,(float)Get(grid,"Y")+12);
                step(start,false,0);step(start,true,0);
                step(new Vector2(120,310),true,0);
                Main.mouseX=120;Main.mouseY=310;Main.mouseLeftRelease=true;
                graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                step(new Vector2(120,310),false,0);
                Require(NativeReforgeChecks.Total(Main.LocalPlayer)==money && Main.reforgeItem.prefix==0,"drag onto hammer is not a paid press");
            }
            Main.reforgeItem=item;Call(panel,"Close");
            NativeReforgeChecks.Sample(input,false);
            Console.WriteLine("PASS Goblin: original inventory with empty slot, full catalog, toggle, independent homonyms, rapid gestures, wheel and last target.");
        }
    }
}
