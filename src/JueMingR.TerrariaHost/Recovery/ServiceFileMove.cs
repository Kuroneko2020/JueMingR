using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Terraria.IO;
using Terraria.Utilities;
using JueMingR.TerrariaHost.Onboarding;

namespace JueMingR.TerrariaHost.Recovery
{
    // PlayerFileData switches paths after the primary write, deletion and
    // map operations. A later exception does not undo the player file write.
    // Scope evidence to that one source; never follow map or favorite files.
    internal static class ServiceFileMove
    {
        private sealed class Attempt
        {
            internal string From,To;
            internal bool Cloud;
            internal bool Deleted;
        }
        [ThreadStatic] private static Attempt current;
        private static HostRecovery Host=>RecoveryHooks.Installed;

        internal static void Install(Harmony harmony)
        {
            var type=typeof(ServiceFileMove);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(FileUtilities),"Delete"),
                transpiler:new HarmonyMethod(type,nameof(WatchCloudDelete)));
            foreach(string move in new[]{"MoveToCloud","MoveToLocal"})
            {
                harmony.Patch(AccessTools.DeclaredMethod(typeof(FileUtilities),move),
                    transpiler:new HarmonyMethod(type,nameof(WatchWrite)));
                harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerFileData),move),
                    prefix:new HarmonyMethod(type,nameof(Begin)),finalizer:new HarmonyMethod(type,nameof(End)));
            }
        }

        private static void Begin(PlayerFileData __instance,out Attempt __state)
        {
            __state=current;
            current=Host!=null && (Host.Nurse.Receipts.Any || Host.Tax.Receipts.Any) &&
                !string.IsNullOrEmpty(__instance.Path) && __instance.Player!=null ?
                new Attempt{From=__instance.Path,Cloud=__instance.IsCloudSave}:null;
        }

        private static IEnumerable<CodeInstruction> WatchWrite(IEnumerable<CodeInstruction> instructions)
        {
            int writes=0;
            var method=AccessTools.DeclaredMethod(typeof(FileUtilities),"WriteAllBytes");
            foreach(var op in instructions)
            {
                yield return op;
                if(!op.Calls(method))continue;
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ServiceFileMove),nameof(Written)));
                writes++;
            }
            if(writes!=1)throw new InvalidOperationException("service-move-write");
        }

        private static void Written(bool ok,string from,string to)
        {
            if(ok && current!=null && from==current.From && current.To==null)current.To=to;
        }

        private static IEnumerable<CodeInstruction> WatchCloudDelete(IEnumerable<CodeInstruction> instructions)
        {
            var delete=AccessTools.DeclaredMethod(typeof(Terraria.Social.Base.CloudSocialModule),"Delete");
            int sites=0;
            foreach(var op in instructions)
            {
                yield return op;
                if(!op.Calls(delete))continue;
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(ServiceFileMove),nameof(Deleted)));
                sites++;
            }
            if(sites!=1)throw new InvalidOperationException("service-move-delete");
        }

        private static void Deleted(bool ok,string path)
        {
            if(ok && current!=null && current.Cloud && current.From==path && current.To!=null)current.Deleted=true;
        }

        private static Exception End(Attempt __state,Exception __exception,bool __runOriginal)
        {
            var move=current;
            current=__state;
            if(move?.To==null || !__runOriginal)return __exception;
            try
            {
                string from=CharacterIdentity.Key(move.From,move.Cloud);
                string to=CharacterIdentity.Key(move.To,!move.Cloud);
                // Local recycle-bin transfer returns void. Missing/denied
                // paths cannot establish deletion. Until confirmed replacement
                // keep the old position too, unless cloud deletion succeeded.
                Host.Tax.Receipts.CopyStatus(from,to);
                Host.Nurse.Receipts.CopyStatus(from,to);
                if(move.Deleted)
                {
                    Host.Tax.Receipts.Replaced(from);
                    Host.Nurse.Receipts.Replaced(from);
                }
            }
            catch(Exception error)
            {
                Host?.Items.BusinessReport?.Report("recovery","move",__exception??error,"identity-unconfirmed",
                    cleanup:__exception==null?null:error);
            }
            return __exception;
        }
    }
}
