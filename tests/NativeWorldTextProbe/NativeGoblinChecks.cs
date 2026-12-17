using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JueMingR.Features.Processing;
using JueMingR.Platform.Hotkeys;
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
            foreach(var size in new[]{new[]{1440,900,150},new[]{995,807,120},new[]{960,440,100},new[]{898,793,100}})
            {
                Main.screenWidth=size[0];Main.screenHeight=size[1];PlayerInput.CacheOriginalScreenDimensions();Main.UIScale=size[2]/100f;
                Require(Math.Abs(Main.UIScale-size[2]/100f)<.001f && Main.UIScaleMatrix.M11==Main.UIScale,"actual UI scale "+size[2]);
                NativeReforgeChecks.Sample(input,false,40,120);Main.mouseX=40;Main.mouseY=120;
                void Draw(string tag=null)
                {
                    if(tag==null)graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                    else graphics.Image(Path.Combine(output,"processing-goblin-"+tag+".png"),draw,Main.UIScaleMatrix,size[0],size[1]);
                }
                Draw(size[0]==1440?"off":size[0].ToString());
                Require((bool)Get(panel,"ready"),"goblin button with closed F5");
                var cells=(Array)Get(panel,"cells");
                var folds=(Array)Get(panel,"folds");
                var toggle=Get(Get(panel,"toggle"),"Rect");
                float width=(float)Get(toggle,"Width"),labelWidth=(float)Get(Get(Get(panel,"toggle"),"TextSize"),"Width");
                Require((float)Get(toggle,"X")==50 && (float)Get(toggle,"Y")>325 && width-labelWidth<=21,"compact switch under the slot, below native hammer");
                int builds=(int)Get(panel,"LayoutBuilds");
                Draw();
                Require(builds==(int)Get(panel,"LayoutBuilds"),"idle inventory draw reuses measured cells");
                Action<Vector2,bool,int> step=(point,left,wheel)=>
                {
                    NativeToolsUiChecks.UiFrame(context,point*Main.UIScale,left,new Microsoft.Xna.Framework.Input.Keys[0],wheel);
                    Require(!Main.mouseLeft && PlayerInput.ScrollWheelDeltaForUI==0 && PlayerInput.ScrollWheelDelta==0,"shell consumes grid gestures before vanilla use");
                    Require((bool)Get(panel,"OwnsPointer") && (!left || (bool)Get(panel,"ConsumeLeft")) && (wheel==0 || (bool)Get(panel,"ConsumeWheel")),"grid input has one owner");
                };
                Action<int> click=id=>
                {
                    var rect=id>=cells.Length?folds.GetValue(id-cells.Length):Get(id==0?Get(panel,"toggle"):cells.GetValue(id),"Rect");
                    Require((float)Get(rect,"Width")>0,"clicked target is presented "+id);
                    var point=NativeToolsUiChecks.Point(rect);
                    step(point,false,0);step(point,true,0);step(point,false,0);
                };
                int[] shown()=>Enumerable.Range(1,cells.Length-1).Where(id=>cells.GetValue(id)!=null).ToArray();
                int[] featured={81,84,15,82,20,17,83,28,26,85,86,87,59,60,57,65,72,68,76,80,66};
                var area=new Vector2(150,380);
                if(size[1]==440)
                {
                    Require((int)Get(panel,"rows")==1,"short viewport exposes a complete row");
                    step(area,false,-24000);Draw();
                    click(cells.Length+5);Draw();
                    step(area,false,-24000);Draw("short-end");
                    Require(shown().Contains(67) && (float)Get(Get(panel,"grid"),"Bottom")<=440,"last expanded accessory reachable without clipped controls");
                    click(cells.Length+5);Draw();
                    step(area,false,24000);Draw();
                    Require(shown().Contains(81),"short viewport can collapse from inside the section and return to the first row");
                    continue;
                }
                if(size[0]!=1440)
                {
                    Require(shown().SequenceEqual(featured.OrderBy(id=>id)),"all six groups and top accessory choices visible without scrolling");
                    click(81);click(81);poll();
                    continue;
                }
                Require(shown().Length==0 && (int)Get(panel,"CatalogBuilds")==0 && !(bool)Call(panel,"Claims",area),"off state skips catalog and hit area");
                NativeToolsUiChecks.UiFrame(context,area*Main.UIScale,false,Array.Empty<Keys>(),120);
                Require(!(bool)Get(panel,"OwnsPointer") && PlayerInput.ScrollWheelDeltaForUI==120,"off state releases wheel and hover");
                click(0);poll();Draw("1440");
                Require(settings.Value.Enabled && shown().SequenceEqual(featured.OrderBy(id=>id)),"independent button opens featured rows even with empty slot");
                var hints=(string[])Get(panel,"tips");
                Require(!Equals(Get(cells.GetValue(81),"Text"),Get(cells.GetValue(84),"Text")) && hints[84].Contains("泰拉悠悠球") &&
                    hints[56].Contains("-20%") && hints[93].Contains("-25%") && hints[20]!=hints[43] && hints[42]!=hints[76] && hints[18]!=hints[75],"shared names are explained without raw IDs");
                click(81);click(84);click(81);
                var seen=new HashSet<int>(featured);
                for(int i=0;i<folds.Length;i++)
                {
                    click(cells.Length+i);Draw();
                    seen.UnionWith(shown());
                    if(i==3){click(97);poll();Draw("expanded");}
                    if((int)Get(panel,"top")<(int)Get(panel,"maxTop"))
                    {
                        step(area,false,-120);Draw();
                        seen.UnionWith(shown());
                    }
                    click(cells.Length+i);Draw();
                }
                Require(seen.SetEquals(Enumerable.Range(1,97)) && shown().SequenceEqual(featured.OrderBy(id=>id)),"disclosures and wheel reach all 97 prefixes then restore featured choices");
                Require(settings.Ready && settings.Value.Prefixes.OrderBy(i=>i).SequenceEqual(new[]{84,97}) && ((string)Get(panel,"summary")).Contains("1 项已折叠") && NativeReforgeChecks.Total(Main.LocalPlayer)==money,"rapid choices and folds keep all targets and never pay");
                Main.reforgeItem=item;
                NativeToolsUiChecks.UiFrame(context,new Vector2(40,120),false);
                Draw("selected");
                int catalogs=(int)Get(panel,"CatalogBuilds"),value=item.value;
                builds=(int)Get(panel,"LayoutBuilds");
                var owner=Get(Get(context,"Processing"),"Reforge");
                var firstCell=cells.GetValue(81);
                long fee=(long)Get(owner,"quote");
                try
                {
                    item.value+=300;
                    graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                    Require(fee>0 && fee+100==(long)Get(owner,"quote"),"changed item value updates native fee");
                    Require(catalogs==(int)Get(panel,"CatalogBuilds") && builds==(int)Get(panel,"LayoutBuilds") && ReferenceEquals(firstCell,cells.GetValue(81)),"two real quotes with unchanged grid geometry reuse catalog, measurements and buttons");
                }
                finally{item.value=value;}
                graphics.Pixels(draw,Main.UIScaleMatrix,size[0],size[1]);
                var start=NativeToolsUiChecks.Point(Get(cells.GetValue(84),"Rect"));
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
                step(start,false,0);Draw("hover");
                click(cells.Length);Draw();
                click(0);poll();Draw("off-item");
                Require(shown().Length==0 && !(bool)Call(panel,"Claims",start) && !settings.Value.Enabled,"turning off hides every old candidate and releases its region");
                click(0);poll();Draw();
                Require(shown().SequenceEqual(featured.OrderBy(id=>id)) && settings.Value.Prefixes.OrderBy(i=>i).SequenceEqual(new[]{84,97}) && NativeReforgeChecks.Total(Main.LocalPlayer)==money,"reenabling retains hidden choices, resets folds and never pays");
                var bindings=(HotkeyBindings)Get(Get(shell,"hotkeys"),"Bindings");
                Require(HotkeyChord.TryParse("J",out var chord,out var reason) && bindings.TrySet("processing.reforge",chord,null,out _,out reason),"isolated reforge hotkey "+reason);
                NativeQuickItemChecks.Until(()=>{bindings.Poll();return !bindings.Busy;});
                var free=new Vector2(990,720);
                NativeToolsUiChecks.UiFrame(context,free,false);
                // This fixture calls DrawInventory without the outer Main draw
                // which clears mouseInterface after a native hover. Retire the
                // previous hammer hover on this free-pointer sample.
                Main.LocalPlayer.lastMouseInterface=Main.LocalPlayer.mouseInterface;Main.LocalPlayer.mouseInterface=false;
                NativeToolsUiChecks.UiFrame(context,free,false,Keys.J);poll();Draw();
                Require(!settings.Value.Enabled && shown().Length==0 && !(bool)Call(panel,"Claims",start),"keyboard switch closes grid and retires old hit regions, dispatch="+Get(shell,"dispatchGameplay")+" enabled="+settings.Value.Enabled);
                NativeToolsUiChecks.UiFrame(context,start*Main.UIScale,false);
                NativeToolsUiChecks.UiFrame(context,start*Main.UIScale,false,Keys.J);poll();Draw();
                Require(settings.Value.Enabled && shown().Length==21 && NativeReforgeChecks.Total(Main.LocalPlayer)==money,"released region accepts keyboard enable without click-through");
                NativeToolsUiChecks.UiFrame(context,free,false);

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
            NativeProcessingUiChecks.Save(settings,new ProcessingOptions(true,new[]{"旧名称甲","旧名称乙","旧名称丙"}));
            graphics.Image(Path.Combine(output,"processing-goblin-legacy.png"),draw,Main.UIScaleMatrix,Main.screenWidth,Main.screenHeight);
            Require(((string)Get(panel,"unknown")).Contains("3 项") && settings.Value.Names.Count==3,"legacy footer identifies multiple retained names");
            Main.reforgeItem=item;Call(panel,"Close");
            NativeReforgeChecks.Sample(input,false);
            Console.WriteLine("PASS Goblin: slot switch, hidden off state, shared J binding, 21 featured choices, 97 via disclosures, short viewport navigation, homonyms, rapid gestures, physical mouse filtering, independent keys, no drag payment, native quotes reuse cells, legacy count.");
        }
    }
}
