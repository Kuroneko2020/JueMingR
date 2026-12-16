using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JueMingR.Features.Processing;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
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
                NativeToolsUiChecks.UiFrame(context,new Vector2(40,120),false);
                graphics.Image(Path.Combine(output,"processing-goblin-selected.png"),draw,Main.UIScaleMatrix,size[0],size[1]);
                int catalogs=(int)Get(panel,"CatalogBuilds"),value=item.value;
                builds=(int)Get(panel,"LayoutBuilds");
                var owner=Get(Get(context,"Processing"),"Reforge");
                var firstCell=cells.GetValue(1);
                long fee=(long)Get(owner,"quote");
                string price=(string)Get(panel,"price");
                try
                {
                    item.value+=300;
                    graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                    Require(fee>0 && fee+100==(long)Get(owner,"quote") && price!=(string)Get(panel,"price"),"changed item value updates native fee and displayed quote");
                    Require(catalogs==(int)Get(panel,"CatalogBuilds") && builds==(int)Get(panel,"LayoutBuilds") && ReferenceEquals(firstCell,cells.GetValue(1)),"two real quotes with unchanged grid geometry reuse catalog, measurements and buttons");
                }
                finally{item.value=value;}
                graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                var start=NativeToolsUiChecks.Point(Get(panel,"grid"));
                var keyboard=PlayerInput.CurrentProfile.InputModes[InputMode.Keyboard];
                var inventory=keyboard.KeyStatus["Inventory"];
                try
                {
                    keyboard.KeyStatus["Inventory"]=new List<string>{"I","Mouse1","Mouse2"};
                    var outside=new Vector2(40,120);
                    // UiFrame injects the merged sample. Present a physical
                    // release before switching to the pre-mapping test path.
                    Frame(outside,0,false,false);
                    Frame(outside,1,false,true);Frame(outside,0,false,false);
                    Frame(start,0,true,true);
                    Frame(NativeToolsUiChecks.Point(Get(Get(panel,"toggle"),"Rect")),0,true,true);
                    Frame(start,2,false,false);Frame(start,0,false,false);
                    Frame(start,1,false,false);
                    Frame(start,1,true,true);
                    Frame(new Vector2(120,310),1,false,false);
                    Main.mouseX=120;Main.mouseY=310;Main.mouseLeftRelease=true;
                    graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                    Frame(new Vector2(120,310),0,false,false);
                }
                finally{keyboard.KeyStatus["Inventory"]=inventory;}
                Require(NativeReforgeChecks.Total(Main.LocalPlayer)==money && Main.reforgeItem.prefix==0,"drag onto hammer is not a paid press");

                void Frame(Vector2 point,int button,bool keys,bool expectInventory)
                {
                    point*=Main.UIScale;
                    Call(input,"BeginUpdate");Call(shell,"BeforeInput");
                    PlayerInput.MouseInfo=new MouseState((int)point.X,(int)point.Y,0,button==1?ButtonState.Pressed:ButtonState.Released,ButtonState.Released,button==2?ButtonState.Pressed:ButtonState.Released,ButtonState.Released,ButtonState.Released);
                    var tokens=new List<string>();if(button!=0)tokens.Add("Mouse"+button);
                    PlayerInput.Triggers.Reset();Call(input,"AfterNativeMouse",tokens);
                    if(keys){tokens.Add("I");tokens.Add("W");}
                    foreach(string key in tokens)keyboard.Processkey(PlayerInput.Triggers.Current,key,InputMode.Keyboard);
                    PlayerInput.Triggers.Update();
                    Main.mouseX=(int)point.X;Main.mouseY=(int)point.Y;
                    Main.mouseLeft=PlayerInput.Triggers.Current.MouseLeft;Main.mouseRight=PlayerInput.Triggers.Current.MouseRight;
                    Main.keyState=keys?new KeyboardState(Keys.I,Keys.W):new KeyboardState();
                    Call(input,"AfterMapping");Call(input,"AfterKeyboardRefresh");
                    Call(shell,"ProcessInput");Call(context,"UpdateRuntime");Call(context,"UpdateShell");
                    Require(!(bool)Get(shell,"Failed") && PlayerInput.Triggers.Current.Inventory==expectInventory && PlayerInput.Triggers.Current.Up==keys && Main.keyState.IsKeyDown(Keys.W)==keys,"independent keyboard actions survive hover and click, UI mouse sources cannot open Inventory at "+point+" button="+button+" tokens="+string.Join(",",tokens)+" Inventory="+PlayerInput.Triggers.Current.Inventory+" Up="+PlayerInput.Triggers.Current.Up+" W="+Main.keyState.IsKeyDown(Keys.W));
                }
            }
            NativeProcessingUiChecks.Save(settings,new ProcessingOptions(false,new[]{"旧名称甲","旧名称乙","旧名称丙"}));
            graphics.Image(Path.Combine(output,"processing-goblin-legacy.png"),draw,Main.UIScaleMatrix,Main.screenWidth,Main.screenHeight);
            Require(((string)Get(panel,"unknown")).Contains("3 项") && settings.Value.Names.Count==3,"legacy footer identifies multiple retained names");
            Main.reforgeItem=item;Call(panel,"Close");
            NativeReforgeChecks.Sample(input,false);
            Console.WriteLine("PASS Goblin: original inventory, catalog, homonyms, rapid gestures, wheel, physical mouse filtering, independent keys, no drag payment, quote changes reuse measured cells, legacy count.");
        }
    }
}
