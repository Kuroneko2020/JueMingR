using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Llm;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeCompanionFieldChatChecks
    {
        private static Player unobservedExtractionBody;

        private static void InterruptExtractionAtNativeUse(Player __instance)
        {
            if (ReferenceEquals(__instance, unobservedExtractionBody)) __instance.controlUseItem = false;
        }

        internal static void CheckExtractionContinuation(object host, Player body, Func<string> observeStation, Action tick)
        {
            using (var chat = new FieldChat(host, body, tick))
            {
                var profile = (CompanionProfile)Get(chat.Actor, "Profile");
                int Silt() => body.inventory.Where(item => item.type == ItemID.SiltBlock).Sum(item => item.stack);
                void Refill()
                {
                    for (int i = 0; i < body.inventory.Length; i++) if (body.inventory[i].type == ItemID.SiltBlock) body.inventory[i] = new Item();
                    body.inventory[0] = new Item(ItemID.SiltBlock) { stack = 7 };
                }
                CompanionTaskSnapshot Start(string suffix, int units, bool conditioned = false)
                {
                    string material = Lang.GetItemNameValue(ItemID.SiltBlock);
                    string extraction = (conditioned ? "背包有木头时，" : "") +
                        (units == 2 ? "提炼两份" : "提炼一份") + material + "，用这台提炼机";
                    string raw = extraction + suffix + "。";
                    var arguments = Tool("arguments", ("target", observeStation()), ("item_type", (int)ItemID.SiltBlock), ("amount", units)).Arguments;
                    var operations = new List<object> { conditioned ?
                        Tool("step", ("operation", "extract_item"), ("arguments", arguments), ("condition", ItemCondition(ItemID.Wood, execution: true))).Arguments :
                        Tool("step", ("operation", "extract_item"), ("arguments", arguments)).Arguments };
                    var effects = new List<object> { conditioned ?
                        Tool("effect", ("effect", "extract_item"), ("scope", arguments), ("evidence", extraction),
                            ("condition", ItemCondition(ItemID.Wood))).Arguments :
                        Tool("effect", ("effect", "extract_item"), ("scope", arguments)).Arguments };
                    if (suffix.Length != 0)
                    {
                        operations.Add(conditioned ?
                            Tool("step", ("operation", "stand_by"), ("arguments", Tool("empty").Arguments), ("condition", ItemCondition(ItemID.Gel, execution: true))).Arguments :
                            Tool("step", ("operation", "stand_by"), ("arguments", Tool("empty").Arguments)).Arguments);
                        effects.Add(conditioned ?
                            Tool("effect", ("effect", "stand_by"), ("evidence", suffix.TrimStart('，')),
                                ("condition", ItemCondition(ItemID.Gel))).Arguments :
                            Tool("effect", ("effect", "stand_by")).Arguments);
                    }
                    var seal = NativeCompanionContinuityChecks.ProtocolReply(null,
                        Wire("work-request", Tool("interpret_player_request", ("act", "commission"), ("evidence", raw), ("effects", effects.ToArray()))));
                    chat.Replay(raw, null, (_, request, round) => round == 1 ? NativeCompanionContinuityChecks.ProtocolReply(null,
                        Wire("work-submit", Tool("start_local_task", ("steps", operations.ToArray())))) :
                        new LlmTurn("按原版提炼回执继续。", Array.Empty<LlmToolCall>(), "{}"), meaning: seal);
                    var accepted = chat.Current;
                    Require(accepted?.IsActive == true && accepted.GoalId != Guid.Empty && accepted.StepCount == operations.Count,
                        "the ordinary chat entry admitted the actual extraction and optional tail: " + chat.Transcript());
                    return accepted;

                    object ItemCondition(int type, bool execution = false)
                    {
                        var fields = new Dictionary<string, object> { ["observation"] = "has_item",
                            ["arguments"] = Tool("item", ("item_type", type)).Arguments, ["expected"] = true, ["wait"] = true };
                        if (execution) fields["timeout_ticks"] = 1200;
                        return fields;
                    }
                }

                void WaitHandReleased(int remaining, Guid task)
                {
                    for (int frame = 0; frame < 320 && (Silt() > remaining || GetOptional(chat.Actor, "TaskWorldHand") != null); frame++) tick();
                    Require(Silt() == remaining && GetOptional(chat.Actor, "TaskWorldHand") == null && chat.TaskSnapshot(task).IsActive,
                        "the original native debit and hand release occurred before the next task/tail: " + chat.TaskSnapshot(task).Detail);
                }

                Refill();
                var stopped = Start("，然后在这儿等我", 2);
                WaitHandReleased(5, stopped.TaskId);
                Call(host, "StopTask", profile.OwnerId, profile.Id, stopped.TaskId);
                for (int i = 0; i < 70; i++) tick();
                var stop = chat.TaskSnapshot(stopped.TaskId);
                Require(stop.State == "cancelled" && stop.Attempts.Count == 1 && stop.Attempts[0].Completed == 2 && Silt() == 5,
                    "an explicit stop records old native debits and never starts the original tail");
                var next = Start("", 1);
                var done = chat.Finish(260);
                Require(done.TaskId == next.TaskId && done.State == "succeeded" && Silt() == 4,
                    "the same chat can independently admit a new extraction with exactly its one debit");
                Console.WriteLine("R6 WORK CHAT stop=2 tail=0 new-command-debit=1");

                for (int bookedAtDeath = 1; bookedAtDeath <= 2; bookedAtDeath++)
                {
                    Refill();
                    var prior = Start("，然后原地等我", 2);
                    WaitHandReleased(7 - bookedAtDeath, prior.TaskId);
                    var originalAttempt = chat.TaskSnapshot(prior.TaskId).Attempts.Last().AttemptId;
                    body.KillMe(PlayerDeathReason.ByCustomReason("isolated extraction body retirement"), 999, 0);
                    Require(body.dead, "a genuine vanilla softcore death retired the work controller");
                    body.respawnTimer = 1;
                    NativeQuickItemChecks.Until(() => { tick(); return !body.dead; });
                    CompanionTaskSnapshot continued = chat.Current;
                    for (int tickIndex = 0; tickIndex < 760 && (continued.TaskId == prior.TaskId || continued.IsActive); tickIndex++)
                    {
                        tick();
                        continued = chat.Current;
                    }
                    var oldReceipt = chat.TaskSnapshot(prior.TaskId).Attempts.Single();
                    Require(continued.GoalId == prior.GoalId && continued.TaskId != prior.TaskId && continued.State == "succeeded" &&
                        continued.Attempts.Last().Operation == "stand_by" && continued.Attempts.Last().State == "succeeded" &&
                        Silt() == 5 && oldReceipt.AttemptId == originalAttempt && oldReceipt.Completed == bookedAtDeath &&
                        continued.Attempts.Count == (bookedAtDeath == 1 ? 2 : 1),
                        "native recovery preserves the original target/attempt, does only the genuinely unspent remainder and then the tail: " +
                        continued.State + " / " + continued.Detail + " silt=" + Silt() + " original=" + oldReceipt.Completed);
                    if (bookedAtDeath == 1)
                        Require(continued.Attempts[0].Operation == "extract_item" && continued.Attempts[0].Completed == 2,
                            "the continuation displays two actually consumed inputs cumulatively under the stable original effect");
                    Console.WriteLine("R6 WORK DEATH initial=" + bookedAtDeath + " total=2 explicit-tail=stand_by original-attempt-preserved=True");
                    Call(host, "StopTask", profile.OwnerId, profile.Id, continued.TaskId);
                }

                Refill();
                body.inventory[11] = new Item(ItemID.Wood);
                body.inventory[12] = new Item();
                var conditionalJob = Start("，然后等背包里有凝胶再原地等我", 2, conditioned: true);
                WaitHandReleased(5, conditionalJob.TaskId);
                var conditionedReceipt = chat.TaskSnapshot(conditionalJob.TaskId).Attempts.Single();
                body.KillMe(PlayerDeathReason.ByCustomReason("验证有条件的已结算原版提炼"), 999, 0);
                Require(body.dead, "conditioned extraction retires on a real softcore death");
                body.inventory[11] = new Item();
                body.respawnTimer = 1;
                NativeQuickItemChecks.Until(() => { tick(); return !body.dead; });
                for (int frame = 0; frame < 45; frame++) tick();
                var waitingTail = chat.Current;
                Require(waitingTail.TaskId != conditionalJob.TaskId && waitingTail.GoalId == conditionalJob.GoalId &&
                    waitingTail.State == "waiting" && waitingTail.Attempts.Count == 0 && Silt() == 5,
                    "the old condition does not retry a settled debit, and the original tail still waits for its own material: " + waitingTail.Detail);
                body.inventory[12] = new Item(ItemID.Gel);
                var conditionedDone = chat.Finish(100);
                Require(conditionedDone.State == "succeeded" && conditionedDone.Attempts.Single().Operation == "stand_by" &&
                    chat.TaskSnapshot(conditionalJob.TaskId).Attempts.Single().AttemptId == conditionedReceipt.AttemptId && Silt() == 5,
                    "only the original tail settles after its actual material appears, keeping the original debit and attempt");
                Console.WriteLine("PASS FOLLOWUP extraction conditional debit=2, old condition now false, original tail waited then succeeded, paid again=0.");
                Call(host, "StopTask", profile.OwnerId, profile.Id, conditionedDone.TaskId);

                Refill();
                var interrupted = Start("，然后原地等我", 2);
                var nativeUse = AccessTools.Method(typeof(Player), "PlaceThing_ItemInExtractinator");
                var originalControl = new Harmony("JueMingR.Tests.WorldRepair.ExtractionWithoutReceipt");
                bool submitted = false;
                try
                {
                    unobservedExtractionBody = body;
                    originalControl.Patch(nativeUse, prefix: new HarmonyMethod(typeof(NativeCompanionFieldChatChecks), nameof(InterruptExtractionAtNativeUse)));
                    for (int frame = 0; frame < 160 && !submitted; frame++)
                    {
                        tick();
                        submitted = GetOptional(chat.Actor, "TaskWorldHand") is object hand && (bool)Get(hand, "Submitted");
                    }
                    Require(submitted && Silt() == 7, "original native ItemCheck was entered but released its use, so no original debit is observed");
                    body.KillMe(PlayerDeathReason.ByCustomReason("isolated extraction without original receipt"), 999, 0);
                }
                finally
                {
                    originalControl.UnpatchAll(originalControl.Id);
                    unobservedExtractionBody = null;
                }
                Require(body.dead, "the submitted but unconfirmed native hand retired on an actual softcore death");
                body.respawnTimer = 1;
                NativeQuickItemChecks.Until(() => { tick(); return !body.dead; });
                for (int frame = 0; frame < 120; frame++) tick();
                var unreconciled = chat.TaskSnapshot(interrupted.TaskId);
                Require(unreconciled.State == "cancelled" && unreconciled.Attempts.Single().State == "unconfirmed" &&
                    unreconciled.Attempts.Single().Issued && Silt() == 7 && chat.Current.TaskId == interrupted.TaskId,
                    "a closed uncertain original attempt never resubmits that unit or starts the original tail");
                var authorizedFresh = Start("", 1);
                Require(chat.Finish(260).TaskId == authorizedFresh.TaskId && Silt() == 6,
                    "an independent explicit new native attempt remains available after the old observation window closed");
                Console.WriteLine("R6 WORK CLOSED-UNKNOWN old-autoresubmit=0 old-tail=0 separately-authorized=1");
            }
        }
    }
}
