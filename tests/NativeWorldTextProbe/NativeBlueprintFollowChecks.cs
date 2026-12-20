using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using JueMingR.Features.Blueprint;
using JueMingR.Infrastructure.Blueprint;
using JueMingR.Infrastructure.Storage;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    // Only the device textures, final SpriteBatch calls and native interface
    // callbacks use CPU stand-ins. No window, pass or commit receipt is injected.
    internal static class NativeBlueprintFollowChecks
    {
        private const BindingFlags F = BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
        private static int crosses, sprites;
        private static Texture2D tile;
        private static bool Draw(object[] __args)
        {
            if (__args[0] == tile && tile != null) sprites++;
            if (__args[1] is Rectangle rect && rect.Width == 13 && rect.Height == 2) crosses++;
            return false;
        }
        private static bool Texture(ref Texture2D __result) { __result = tile; return false; }

        internal static void Run(object context)
        {
            var host = Get(context,"Blueprint"); var input = Get(context,"Input"); var layer = Get(host,"World");
            var pointer = Get(host,"Pointer"); var field = pointer.GetType().GetField("current",F);
            var original = field.GetValue(null); var position = Main.screenPosition;
            var zoom = Main.GameViewMatrix; var scale = PlayerInput.RawMouseScale;
            var pixel = TextureAssets.MagicPixel; var batch = Main.spriteBatch;
            int sw=Main.screenWidth, sh=Main.screenHeight; float gravity=Main.LocalPlayer.gravDir;
            var oldLibrary = Get(host,"Library"); var oldHistory = Get(host,"projectionHistory");
            var world = Main.ActiveWorldFileData;
            var patch = new Harmony("JueMingR.Tests.FollowWorld");
            string root=Path.Combine(Terraria.Program.SavePath,"follow");
            var library = new LibraryState(new FileBlueprintLibrary(Path.Combine(root,"templates")));
            BlueprintSceneHistory Owner() => new BlueprintSceneHistory(scope=>new AtomicFileDocument(Path.Combine(root,scope,"scene.bin"),Int32.MaxValue,true));
            var history=Owner();
            void Set(string key,object value) => host.GetType().GetField(key,F).SetValue(host,value);
            void Menu() { Main.gameMenu=true; Call(context,"UpdateRuntime"); }
            void Step() { NativeQuickItemChecks.Sample(input,Array.Empty<Keys>()); NativeQuickItemChecks.BeginWorldStep(); Call(context,"UpdateRuntime"); Call(host,"Poll"); }
            void Enter() { Main.gameMenu=false; NativeQuickItemChecks.Until(()=>{Step();return (bool)Get(host,"ProjectionPersistenceReady");}); }
            string Mode() => Get(host,"ProjectionMode").ToString();
            object[] Scene() => ((IEnumerable)Get(host,"ProjectionScene")).Cast<object>().ToArray();
            void Hook(string name,params object[] args) => pointer.GetType().GetMethod(name,F).Invoke(null,args);
            int mouse=0;
            void Frame(bool left,bool draw=true,bool covered=false)
            {
                Main.LocalPlayer.mouseInterface=Main.mouseText=false;
                PlayerInput.MouseInfo=new MouseState(mouse,328,0,left?ButtonState.Pressed:ButtonState.Released,
                    ButtonState.Released,ButtonState.Released,ButtonState.Released,ButtonState.Released);
                Main.mouseLeft=left;Main.mouseRight=false;
                Call(input,"BeginUpdate"); FocusHelper.IsSelectedApplication=true;
                var buttons=new List<string>(); if(left)buttons.Add("Mouse1");
                Call(input,"AfterNativeMouse",buttons); PlayerInput.Triggers.Reset(); PlayerInput.Triggers.Current.MouseLeft=left;
                Call(input,"AfterMapping");Main.keyState=new KeyboardState();Call(input,"AfterKeyboardRefresh");
                Call(host,"ProcessInput");
                if(!draw)return;
                Call(Get(layer,"geometry"),"BeginTick"); Call(layer,"Draw");
                Hook("Begin");Main.mouseText=covered;Hook("Boundary");Hook("Resources",true);Hook("End",true);Main.mouseText=false;
            }
            Menu();
            var isolated=NativeBlueprintWorldMatchChecks.EmptyWorld(host,1200,160);
            try
            {
                Set("<Library>k__BackingField",library); Set("projectionHistory",history);
                Main.ActiveWorldFileData=new Terraria.IO.WorldFileData(Path.Combine(root,"s.wld"),false){UniqueId=Guid.NewGuid()};
                Enter(); Call(Get(context,"Shell"),"CloseAndSubmitPosition");
                NativeBlueprintWorldMatchChecks.InitializeMetadata();
                foreach(var method in typeof(SpriteBatch).GetMethods().Where(m=>m.Name=="Draw"))
                    patch.Patch(method,prefix:new HarmonyMethod(typeof(NativeBlueprintFollowChecks),nameof(Draw)));
                Main.spriteBatch=(SpriteBatch)FormatterServices.GetUninitializedObject(typeof(SpriteBatch));GC.SuppressFinalize(Main.spriteBatch);
                TextureAssets.MagicPixel=NativeTargetMotionInputChecks.CpuTexture(1,1);
                var loaded=NativeTargetMotionInputChecks.CpuTexture(4096,4096);
                Main.screenWidth=960; Main.screenHeight=640; Main.LocalPlayer.gravDir=1;
                Main.GameViewMatrix=new Terraria.Graphics.SpriteViewMatrix(null);
                Main.GameViewMatrix.SetViewportOverride(new Viewport(0,0,960,640)); PlayerInput.RawMouseScale=Vector2.One;
                Main.screenPosition=new Vector2(500*16,20*16);field.SetValue(null,pointer);
                foreach(int width in new[]{89,641})
                {
                    var entry=NativeBlueprintPlacementChecks.Seed(library,width,1,"空心"+width);
                    NativeQuickItemChecks.Sample(input,Array.Empty<Keys>());
                    Require((bool)Call(host,"Place",entry),"open sparse library entry");
                    NativeQuickItemChecks.Until(()=>{Call(host,"Poll");return Mode()=="Following";});
                    var candidate=Get(host,"ProjectionCandidate");var renderer=Get(candidate,"Renderer");
                    if(width==89)patch.Patch(renderer.GetType().GetMethod("Resolve",F),prefix:new HarmonyMethod(typeof(NativeBlueprintFollowChecks),nameof(Texture)));
                    mouse=(width==89?48:30)*16+8;crosses=sprites=0;tile=null;
                    Frame(false);Frame(false);
                    Frame(true);Frame(true);
                    Require(Mode()=="Following" && crosses>0,"a cross cannot certify unread source windows");
                    NativeQuickItemChecks.Until(()=>{Call(host,"Poll");Frame(true);return GetOptional(candidate,"Window")!=null && !(bool)Get(candidate,"WindowPending");});
                    Frame(false);Frame(false);
                    if(width==89)
                    {
                        Frame(true);Frame(true);
                        Require(Mode()=="Following" && sprites==0,"visible tile with missing texture cannot be confirmed");
                        tile=loaded.Value;Frame(true);Frame(true);
                        Require(Mode()=="Following" && sprites>0,"valid texture cannot replay a missed press");
                    }
                    else
                    {
                        int Cores() => ((IDictionary)Get(candidate,"Windows")).Count;
                        Require((int)Get(renderer,"CommandCount")==0 && Cores()==1,
                            "one empty center core without a read of either remote endpoint");
                        mouse=8;
                        Frame(true);Frame(true);
                        Require(Mode()=="Following" && Cores()==1 && (bool)Get(candidate,"WindowPending"),
                            "the old, complete center core cannot certify a new cross-core pose");
                        NativeQuickItemChecks.Until(()=>{Call(host,"Poll");Frame(true);return Cores()>1;});
                        Frame(true);
                        Require(Mode()=="Following","arrival of the adjacent core does not replay a held press");
                        mouse=30*16+8;
                    }
                    Frame(false);Frame(false);Frame(true,true,true);Frame(true);Frame(false);Frame(false);
                    Frame(true,false);Frame(true);Frame(false);Frame(false);
                    Require(Mode()=="Following","neither occlusion nor a missed draw admits a held press");
                    long builds=(long)Get(renderer,"BuildCount");
                    Frame(true);Frame(false,false);
                    Require(Mode()=="Committing" && builds==(long)Get(renderer,"BuildCount"),"only the fresh press starts one commit without reloading stable windows");
                    NativeQuickItemChecks.Until(()=>{Call(host,"Poll");return Mode()=="Fixed";});
                    int ox=500+mouse/16-(width-1)/2;
                    var item=Scene().Single();
                    Require((int)Get(item,"OriginX")==ox && (int)Get(item,"OriginY")==40 && (long)Get(item,"CommitOrder")>0,"one committed center pose");
                    Console.WriteLine("Follow width="+width+" origin="+ox+",40 crosses="+crosses+" sprites="+sprites+" windows="+Get(Get(candidate,"Windows"),"Count"));
                    if(width==89){Call(host,"ClearProjection");continue;}
                    NativeQuickItemChecks.Until(()=>{Step();return history.Saved;});
                    Menu();Require(history.Stop(3000),"first scene owner settled");
                    history=Owner();Set("projectionHistory",history);Enter();
                    var restored=Scene().Single();
                    Require((int)Get(restored,"OriginX")==ox && (long)Get(restored,"CommitOrder")== (long)Get(item,"CommitOrder") &&
                        ((BlueprintProjectionIdentity)Get(restored,"Identity")).AssetId==entry.AssetId,"cold scene owner sees the single committed asset");
                    foreach(int edge in new[]{0,640})
                    {
                        NativeQuickItemChecks.Until(()=>{Call(host,"UpdateProjectionWindow",new JueMingR.Platform.WorldTargets.WorldTargetView(ox+edge,40,1,1,0));Call(host,"Poll");
                            return ((IDictionary)Get(restored,"Windows")).Values.Cast<BlueprintProjectionWindow>().Any(w=>w.Cells.Any(c=>c.X==edge && (edge==0?c.TileType==1:c.Wires==1)));});
                    }
                    Console.WriteLine("PASS Follow 641 cold owner + both remote source endpoints");
                }
                NativeCompanionZoneInputChecks.Run(context);
            }
            finally
            {
                patch.UnpatchAll(patch.Id);tile=null;Main.spriteBatch=batch;TextureAssets.MagicPixel=pixel;
                field.SetValue(null,original);Main.screenPosition=position;Main.GameViewMatrix=zoom;PlayerInput.RawMouseScale=scale;
                Main.screenWidth=sw;Main.screenHeight=sh;Main.LocalPlayer.gravDir=gravity;Menu();
                Set("projectionHistory",oldHistory);Set("<Library>k__BackingField",oldLibrary);Main.ActiveWorldFileData=world;
                history.Stop(3000);library.Stop(3000);isolated.Dispose();Enter();
            }
        }
    }
}
