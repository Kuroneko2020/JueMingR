using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Terraria;
using Terraria.IO;
using Terraria.Social.Base;
using JueMingR.TerrariaHost.Onboarding;

namespace JueMingR.TerrariaHost.Recovery
{
    // CreateAndSave can return even when an SSC guard skipped the write.
    // Observe the synchronous native writer, including the cloud result the
    // game discards. No player bytes, filesystem probes or new save requests.
    internal static class ServiceCreation
    {
        private sealed class Attempt
        {
            internal Player Player;
            internal PlayerFileData File;
            internal string Path;
            internal bool Cloud, Written, Accepted;
        }

        private static HostRecovery Host => RecoveryHooks.Installed;
        [ThreadStatic] private static Attempt current;

        internal static void Install(Harmony harmony)
        {
            var type=typeof(ServiceCreation);
            harmony.Patch(AccessTools.Method(typeof(PlayerFileData),"CreateAndSave"),
                prefix:new HarmonyMethod(type,nameof(Begin)),finalizer:new HarmonyMethod(type,nameof(End)));
            harmony.Patch(AccessTools.Method(typeof(Player),"InternalSavePlayerFile"),
                prefix:new HarmonyMethod(type,nameof(BeforeWrite)),postfix:new HarmonyMethod(type,nameof(AfterWrite)),
                transpiler:new HarmonyMethod(type,nameof(CloudResult)));
        }

        private static void Begin(Player __0,out Attempt __state)
        {
            __state=current;
            current=Host!=null && (Host.Tax.Receipts.Any || Host.Nurse.Receipts.Any) ? new Attempt{Player=__0} : null;
        }

        private static void BeforeWrite(PlayerFileData __0)
        {
            var pending=current;
            if(pending==null || !ReferenceEquals(__0.Player,pending.Player) ||
                Main.ServerSideCharacter || __0.ServerSideCharacter || string.IsNullOrEmpty(__0.Path))return;
            pending.File=__0;
            pending.Path=__0.Path;
            pending.Cloud=__0.IsCloudSave;
            pending.Accepted=pending.Written=false;
        }

        private static void AfterWrite(PlayerFileData __0,bool __runOriginal)
        {
            if(current!=null && ReferenceEquals(current.File,__0))
                current.Written=__runOriginal && (!current.Cloud || current.Accepted);
        }

        private static void WroteCloud(bool ok,PlayerFileData file)
        {
            if(current!=null && ReferenceEquals(current.File,file))current.Accepted=ok;
        }

        private static IEnumerable<CodeInstruction> CloudResult(IEnumerable<CodeInstruction> instructions)
        {
            var write=AccessTools.Method(typeof(CloudSocialModule),"Write",new[]{typeof(string),typeof(byte[])});
            int sites=0;
            foreach(var instruction in instructions)
            {
                yield return instruction;
                if(!instruction.Calls(write))continue;
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ServiceCreation),nameof(WroteCloud)));
                sites++;
            }
            if(sites!=1)throw new InvalidOperationException("create-save-cloud-result");
        }

        private static Exception End(Attempt __state,PlayerFileData __result,bool __runOriginal,Exception __exception)
        {
            var pending=current;
            current=__state;
            if(pending==null || !pending.Written || !__runOriginal || __exception!=null ||
                !ReferenceEquals(__result,pending.File) || !ReferenceEquals(__result.Player,pending.Player) ||
                __result.Path!=pending.Path || __result.IsCloudSave!=pending.Cloud)return __exception;
            try
            {
                var key=CharacterIdentity.Key(pending.Path,pending.Cloud);
                Host?.Tax.Receipts.Replaced(key);
                Host?.Nurse.Receipts.Replaced(key);
            }
            catch(Exception failure)
            {
                // An observer cannot annul an already completed creation.
                Host?.Items.BusinessReport?.Report("recovery","create",failure,"identity-unconfirmed");
            }
            return __exception;
        }
    }
}
