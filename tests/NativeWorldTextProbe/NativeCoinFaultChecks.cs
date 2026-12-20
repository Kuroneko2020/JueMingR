using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JueMingR.Features.CoinDeposit;
using Terraria;
using Terraria.UI;
using static NativeWorldTextProbe.NativeInformationChecks;
using static NativeWorldTextProbe.NativeCoinChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCoinFaultChecks
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static int fault;
        internal static void Run(object context, object host)
        { Run(context, host, true); }
        internal static void RunTransactionFaults(object context, object host)
        { Run(context, host, false); }
        private static void Run(object context, object host, bool worldRecovery)
        {
            var p = Main.LocalPlayer; var intent = (CoinIntent)Get(host, "Intent"); var transfer = Get(host, "Transfer");
            NativeCoinMatrix.Reset(p, host);
            Main.tile[40, 40].type = 29; p.inventory[50] = Coin(73, 1); p.bank.item[0] = Coin(71, 1);
            // A real shared member alias must be rejected before entering the
            // native function, not discovered after it can duplicate or clear it.
            Item other = p.bank2.item[0]; p.bank2.item[0] = p.inventory[50];
            long calls = (long)Get(transfer, "NativeCalls"); NativeCoinMatrix.Tick(host, 0, 130);
            Require((long)Get(transfer, "NativeCalls") == calls && !intent.Faulted, "alias refused before native write without inventing a transaction fault");
            p.bank2.item[0] = other; NativeCoinMatrix.Tick(host, 130, 250);
            Require(Total(p.inventory, 58) == 0, "safe prewrite refusal recovers on actual corrected identity");

            var audit = new Harmony("JueMingR.Tests.CoinNativeFaults");
            MethodInfo native = typeof(ChestUI).GetMethod("MoveCoins", Flags, null, new[] { typeof(Item[]), typeof(Item[]), typeof(int) }, null);
            audit.Patch(native, postfix: new HarmonyMethod(typeof(NativeCoinFaultChecks).GetMethod(nameof(AfterNative), Flags)));
            try
            {
                NativeCoinMatrix.Reset(p, host); Main.tile[40, 40].type = 29; p.inventory[50] = Coin(73, 1); p.bank.item[0] = Coin(71, 1);
                long sum = Total(p.inventory, 58) + Total(p.bank.item, 40); fault = 1;
                NativeCoinMatrix.Tick(host, 0, 130);
                Require(intent.Faulted && Get(transfer, "Outcome").ToString() == "Unconfirmed", "exception after real native write retains unknown boundary");
                Require(Total(p.inventory, 58) + Total(p.bank.item, 40) == sum && Total(p.inventory, 58) == 0, "catch never refills pre-transfer wallet or duplicates deposited money");
                calls = (long)Get(transfer, "NativeCalls");
                var settings = (CoinSettings)Get(host, "Settings");
                Require(settings.Set(false), "faulted preference can turn off"); NativeQuickItemChecks.Until(() => { Call(host, "Poll"); return !settings.Busy; });
                object shell=Get(context,"Shell"),state=Get(shell,"State"),page=Get(shell,"items"),renderer=Get(shell,"renderer");
                Set(state,"Ready",true);Call(state,"Navigate",0);Call(state,"RestoreVisible");Call(renderer,"RefreshResources");
                Call(renderer,"Prepare",state,960f,760f,1f);Call(page,"PrepareLayout",Microsoft.Xna.Framework.Matrix.Identity,new Microsoft.Xna.Framework.Vector2(960,760));
                var alerts=new System.Collections.Generic.List<string>();Call(host,"TakeFeedback",(Action<string>)alerts.Add);
                Require(alerts.Any(message=>message.Contains("结果未确认")) && ((string)Get(host,"NameHint")).Contains("结果未确认"),
                    "real unknown transaction alerts and stays readable after turning the feature off");
                int alertCount=alerts.Count;for(int i=0;i<20;i++)Call(host,"TakeFeedback",(Action<string>)alerts.Add);
                Require(alerts.Count==alertCount,"same unknown transaction does not repeat its alert");
                Call(state,"Close");
                Require(settings.Set(true), "faulted preference can turn on without settlement"); NativeQuickItemChecks.Until(() => { Call(host, "Poll"); return !settings.Busy; });
                NativeCoinMatrix.Tick(host, 130, 280);
                var ownership = (JueMingR.Platform.Items.ItemOperationOwnership)Get(Get(host, "Items"), "Ownership");
                Require(!intent.Faulted && (long)Get(transfer,"NativeCalls")==calls && !ownership.AnyProtected && !ownership.SaleBlocked,
                    "off/on with no new money never replays a transfer and does not freeze sales");
                // A zero-return pass still has the entire wallet intact. An
                // exception forbids automatic fallback through a second bank.
                NativeCoinMatrix.Reset(p,host); Main.tile[40,40].type=29;
                p.inventory[50]=Coin(72,5); var interrupted=p.inventory[50];fault=1;
                NativeCoinMatrix.Tick(host,0,300);
                Require(intent.Faulted && (long)Get(transfer,"NativeCalls")==calls+1 && ReferenceEquals(p.inventory[50],interrupted) &&
                    interrupted.stack==5 && !ownership.SaleBlocked && !ownership.AnyProtected,
                    "unchanged movable money cannot replay after a zero-pass fault");
                calls++;
                p.inventory[50]=Coin(72,5);Main.tile[40,40].type=97;p.bank2.item[0]=Coin(71,1);
                NativeCoinMatrix.Tick(host,300,600);
                Require(!intent.Faulted && (long)Get(transfer,"NativeCalls")==calls+1 && p.inventory[50].IsAir &&
                    Total(p.bank2.item,40)==501 && interrupted.stack==5, "replacement coins deposit once in an independent account without restoring previous money");
                calls++;
                // Reproduce both ways an unresolved source used to bypass
                // revalidation: changing denomination and a temporary favorite.
                NativeCoinMatrix.Reset(p,host); Main.tile[40,40].type=29;
                p.inventory[50]=Coin(72,99);fault=1;
                NativeCoinMatrix.Tick(host,0,200);
                Require(intent.Faulted && (long)Get(transfer,"NativeCalls")==++calls,"99 silver retained after empty-bank fault");
                p.GetItem(Coin(72,1),new GetItemSettings(NoText:true,NoSound:true));
                Require(p.inventory[50].type==73 && p.inventory[50].stack==1,"native pickup carries silver into gold");
                NativeCoinMatrix.Tick(host,200,400);
                Require((long)Get(transfer,"NativeCalls")==calls && Total(p.inventory,58)==10000 &&
                    Total(p.bank.item,40)==0,"the real carry cannot reauthorize moving unresolved silver");
                p.inventory[50].favorited=true;p.inventory[51]=Coin(71,1);Main.tile[40,40].type=0;
                Call(Get(host,"Range"),"Clear");
                NativeCoinMatrix.Tick(host,400,520);
                Require(!intent.Faulted && Total(p.inventory,58)==10001,"independent copper can start an independent intent");
                p.inventory[51].TurnToAir();p.inventory[50].favorited=false;Main.tile[40,40].type=29;
                NativeCoinMatrix.Tick(host,520,820);
                Require((long)Get(transfer,"NativeCalls")==calls && Total(p.inventory,58)==10000 &&
                    Total(p.bank.item,40)==0,"restoring the old source after the warning cleared cannot deposit it");
                p.inventory[50].favorited=true;p.inventory[51]=Coin(73,1);p.bank.item[0]=Coin(71,1);
                NativeCoinMatrix.Tick(host,820,1120);
                Require((long)Get(transfer,"NativeCalls")==++calls && Total(p.bank.item,40)==10001 &&
                    p.inventory[50].favorited && p.inventory[50].stack==1 && p.inventory[51].IsAir,
                    "an independent equal coin deposits exactly once while the old coin stays favorited");
                if (!worldRecovery) return;
                var world = Main.ActiveWorldFileData;
                try { Main.ActiveWorldFileData = null; Call(context, "UpdateRuntime"); }
                finally { Main.ActiveWorldFileData = world; }
                Call(context, "UpdateRuntime");
                Require(!intent.Faulted && !ownership.AnyProtected && !ownership.SaleBlocked &&
                    (long)Get(transfer, "NativeCalls") == calls, "identity recovery cannot revive an ended writer or a prior request");
                Main.gamePaused = true;
                try
                {
                    Main.ActiveWorldFileData = new Terraria.IO.WorldFileData(System.IO.Path.Combine(Terraria.Program.SavePath, "coin-new-world.wld"), false);
                    Call(context, "UpdateRuntime");
                    Require(!intent.Faulted && ownership.ProtectedSlots == 0 &&
                        (long)Get(transfer, "NativeCalls") == calls, "positively new world retires old conflict facts without a replay");
                }
                finally { Main.ActiveWorldFileData = world; Call(context, "UpdateRuntime"); Main.gamePaused = false; }
            }
            finally { fault = 0; audit.Unpatch(native, HarmonyPatchType.All, audit.Id); }
            Console.WriteLine("PASS: true native alias admission and post-write exception; no rollback, replay or false success.");
        }
        private static void AfterNative() { if (fault == 1) { fault = 0; throw new InvalidOperationException("isolated-after-real-money-write"); } }
    }
}
