using System;
using System.Collections.Generic;
using System.Linq;
using JueMingR.Platform.Companions;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private const string GoalRequirementsField = "\"requirements\":{\"type\":\"array\",\"maxItems\":12,\"items\":{" +
            "\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"maxLength\":48}," + StepsField +
            ",\"alternatives\":{\"type\":\"array\",\"maxItems\":3,\"items\":{\"type\":\"array\",\"items\":{\"type\":\"object\"}}}}," +
            "\"required\":[\"id\",\"steps\"],\"additionalProperties\":false}}";

        private sealed class GoalRequirement
        {
            internal string Id;
            internal IReadOnlyList<CompanionTaskStep>[] Options;
        }

        private void InterpretGoalRequirements(ChatCommand command, bool revision)
        {
            var run = command.Run;
            if (!revision && run.RequiresSiteStandby)
            { RejectChatTool(command, SiteStandbyRegistrationRequired); return; }
            var args = command.Call.Arguments;
            if (!ChatFields(args, "intent", "subject", "evidence", "requirements", "forbid_wormhole", "goal_id") ||
                !ChatString(args, "subject", 96, out string subject) || !revision && String.IsNullOrWhiteSpace(subject) ||
                !ChatString(args, "evidence", 400, out string evidence) || !run.Authority.GroundGoalSource(evidence) ||
                !ChatBool(args, "forbid_wormhole", out bool? forbid) ||
                !ChatString(args, "goal_id", 36, out var goalId) ||
                !TryReadGoalRequirements(args, run, out var requirements))
            { RejectChatTool(command, "请提供已明确委托的目标，以及有序、已登记的要求和能力参数。"); return; }
            var prior = CurrentChatGoal(run);
            if (revision && (prior == null || prior.Cancelled || !Guid.TryParse(goalId, out var expected) || expected != prior.Id ||
                !taskLedger.TryGetValue(prior.TaskId, out var oldJob) || !oldJob.Active && HasUnsettledResource(oldJob)))
            { RejectChatTool(command, "原目标已变化，或已结束的资源操作尚缺原版回执。"); return; }
            if (revision)
            {
                ReviseFutureRequirement(command, prior, requirements, forbid == true || run.Authority.ForbidsWormhole);
                return;
            }
            if (goalId != null)
            { RejectChatTool(command, "新委托不使用已有目标编号。"); return; }

            var basis = requirements.SelectMany(stage => stage.Options[0]).ToArray();
            bool prohibit = forbid == true || run.Authority.ForbidsWormhole;
            if (!CompleteRequestedFinish(run.Authority, basis) ||
                prohibit && requirements.SelectMany(stage => stage.Options).SelectMany(plan => plan).Any(WormholeStep))
            { RejectChatTool(command, "登记内容遗漏了原委托的收尾，或选择了明确禁止的交通方式。"); return; }
            if (!AuthorizeChatPlan(run, basis, out var cost, out var anchor, declared: true))
            { RejectChatTool(command, cost.Denial ?? ChatAuthority.Denied); return; }
            if (!run.Authority.CompletesCraftRequirements(basis, cost))
            { RejectChatTool(command, "登记的步骤没有保留要求制作的完整数量。"); return; }
            foreach (var stage in requirements)
            {
                foreach (var alternative in stage.Options.Skip(1))
                {
                    if (!AuthorizeChatPlan(run, alternative, out cost, out _, declared: true, staged: true))
                    { RejectChatTool(command, cost.Denial ?? "候选路线超出原委托的权限。"); return; }
                }
            }
            var goal = new ChatGoal
            {
                Boundary = run.Boundary, MessageId = run.Id, Anchor = anchor, Subject = subject.Trim(),
                RawEvidence = run.PlayerText, Stages = requirements,
                Permission = run.Authority, ForbidWormhole = prohibit, Progress = "已登记委托要求，游戏尚未受理计划。"
            };
            run.Intent = GoalIntent.Plan;
            run.Goal = run.Conversation.PendingGoal = goal;
            ReplyToGoal(command, "目标 " + goal.Id.ToString("N") + "。按顺序验证：" +
                String.Join(" → ", requirements.Skip(goal.NextStage).Select(stage => stage.Id)) + "。使用 start_local_task 提交实际步骤。");
        }

        private void ReviseFutureRequirement(ChatCommand command, ChatGoal goal, IReadOnlyList<GoalRequirement> change, bool prohibit)
        {
            var run = command.Run;
            if (goal.Stages == null || change.Count != 1)
            { RejectChatTool(command, "请按现有编号指定一项尚未受理的后续要求。"); return; }
            var stages = goal.Stages.ToArray();
            int index = Array.FindIndex(stages, stage => stage.Id == change[0].Id);
            if (index < goal.NextStage + goal.AdmittedStages)
            { RejectChatTool(command, "指定要求已经受理或不存在，原有任务继续。"); return; }
            if (stages.Skip(index + 1).SelectMany(stage => stage.Options).SelectMany(option => option).Any(UsesStepReference) &&
                change[0].Options.Any(option => option.Count != stages[index].Options[0].Count ||
                    !PreservesStageRequirements(stages[index].Options[0], option, goal.Permission)))
            { RejectChatTool(command, "后面的要求还引用这一步的结果，无法只修改这一项。"); return; }
            foreach (var option in change[0].Options)
            {
                var original = stages[index].Options[0];
                if (!PreservesStageRequirements(original, option, goal.Permission) &&
                    !(SimpleFinish(original.Last()) && SimpleFinish(option.Last()) && original.Last().Operation != option.Last().Operation &&
                      run.Authority.GroundsFutureFinish(option.Last().Operation) &&
                      PreservesStageRequirements(original.Take(original.Count - 1).Append(option.Last()).ToArray(), option, goal.Permission)))
                { RejectChatTool(command, "这项调整丢失了原委托的地点、动作或数量。请保留未明确改变的要求。"); return; }
                // Unchanged production effects keep the original grant. The revision only
                // adds read-only prep or explicitly changes a resource-free finish.
                if (!goal.Permission.Plan(option, out var revisedCost, declared: true))
                { RejectChatTool(command, revisedCost.Denial ?? "此修改超出原委托的地点或资源权限。"); return; }
            }
            stages[index] = change[0];
            prohibit |= goal.ForbidWormhole;
            if (prohibit && stages.Skip(goal.NextStage).SelectMany(stage => stage.Options).SelectMany(option => option).Any(WormholeStep))
            { RejectChatTool(command, "后续要求中仍有虫洞操作。请明确修改相应要求。"); return; }

            // Keep the admitted body work, its anchors, and the original
            // permission's reservation ledger. The revision only replaces its
            // named, still-unadmitted requirement.
            goal.Stages = stages;
            goal.Version++;
            goal.ForbidWormhole = prohibit;
            goal.PlanPending = true;
            goal.PlanOrigins.Add((run.Id, run.PlayerText));
            run.Conversation.ControlEpoch++;
            run.RevisedGoal = true;
            run.Intent = GoalIntent.Revise;
            run.Goal = goal;
            ReplyToGoal(command, "已更新后续要求「" + change[0].Id + "」。当前已受理任务继续。");

            bool SimpleFinish(CompanionTaskStep step) => (step.Operation == "stand_by" || step.Operation == "follow_owner") &&
                step.Arguments.Count == 0 && step.Each.Count == 0 && step.Repeat == 1 && step.Condition == null;
        }

        private bool TryReadGoalRequirements(IReadOnlyDictionary<string, object> args, ChatRun run,
            out IReadOnlyList<GoalRequirement> requirements)
        {
            requirements = null;
            if (!args.TryGetValue("requirements", out var raw) || !(raw is IReadOnlyList<object> list) || list.Count == 0 || list.Count > 12)
                return false;
            var result = new List<GoalRequirement>(list.Count);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in list)
            {
                if (!(field is IReadOnlyDictionary<string, object> requirement) || !ChatFields(requirement, "id", "steps", "alternatives") ||
                    !ChatString(requirement, "id", 48, out var id) || String.IsNullOrWhiteSpace(id) || !ids.Add(id) ||
                    !ReadTaskSteps(requirement, out var proposal) || !BindChatFishingEffects(run, proposal, out var primary, out _) ||
                    !ValidateTaskSteps(primary, 0, out _))
                    return false;
                var options = new List<IReadOnlyList<CompanionTaskStep>> { primary };
                if (requirement.TryGetValue("alternatives", out var alternatives))
                {
                    if (!(alternatives is IReadOnlyList<object> listOfPlans) || listOfPlans.Count > 3) return false;
                    foreach (var alternative in listOfPlans)
                    {
                        if (!ReadTaskSteps(new Dictionary<string, object> { ["steps"] = alternative }, out var proposalOption) ||
                            !BindChatFishingEffects(run, proposalOption, out var option, out _) ||
                            !ValidateTaskSteps(option, 0, out _) || !PreservesStageRequirements(primary, option, run.Authority)) return false;
                        options.Add(option);
                    }
                }
                result.Add(new GoalRequirement { Id = id, Options = options.ToArray() });
            }
            if (result.SelectMany(stage => stage.Options).SelectMany(option => option).Any(UsesStepReference) &&
                result.Any(stage => stage.Options.Any(option => option.Count != stage.Options[0].Count)))
                return false;
            requirements = result;
            return true;
        }

        private bool PreservesStageRequirements(IReadOnlyList<CompanionTaskStep> required, IReadOnlyList<CompanionTaskStep> option,
            ChatAuthority permission)
        {
            // Every registered effect and position is required in order
            // even when the stage ends in standby. Replace only methods that
            // were left open, retaining effect scope, reference and quantity.
            // Only independent read-only preparation can add a step.
            bool usesStepReference = required.Concat(option).Any(UsesStepReference);
            if (RequirementKey(required.Last()) != RequirementKey(option.Last())) return false;
            int next = 0;
            foreach (var step in option)
            {
                if (next < required.Count && RequirementKey(required[next]) == RequirementKey(step)) { next++; continue; }
                if (usesStepReference || !taskOperations.TryGetValue(step.Operation, out var operation) || !operation.Observation) return false;
            }
            return next == required.Count;

            string RequirementKey(CompanionTaskStep step)
            {
                if (step.Each.Count != 0 || usesStepReference)
                    return PlanFingerprint(new[] { step });
                string operation = step.Operation;
                if (permission?.SpawnDestination == "world" && !permission.NamesSpawnMethod && step.Repeat == 1 &&
                    (operation == "move_to" && StepText(step.Arguments, "destination") == "world_spawn" ||
                     operation == "return_to_spawn" && StepText(step.Arguments, "destination") == "world"))
                    return PlanFingerprint(new[] { new CompanionTaskStep("return_to_spawn", new Dictionary<string, object>
                        { ["destination"] = "world" }, 1, step.Condition) });
                string methodField = operation == "craft_item" ? "recipe_id" :
                    operation == "mine_area" && permission?.NamesMethod(step) == false ||
                    operation == "return_to_spawn" && permission?.NamesSpawnMethod == false ? "item_type" : null;
                var args = step.Arguments.Where(pair => pair.Key != methodField &&
                    (operation != "mine_area" || pair.Key != "effect_evidence" && pair.Key != "scope_evidence" && pair.Key != "material_evidence"))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                if (operation == "investigate_site" && StepText(args, "finish") == "fish" &&
                    (args.ContainsKey("biome") || args.ContainsKey("liquid")))
                {
                    args.Remove("site");
                    return PlanFingerprint(new[] { new CompanionTaskStep(operation, args, step.Repeat, step.Condition) });
                }
                if (operation == "investigate_site" && StepText(args, "finish") == "fish" && StepText(args, "site") != null &&
                    !args.ContainsKey("item_type") && !args.ContainsKey("finish_if_blocked") ||
                    operation == "fish_at" && StepText(args, "destination") == "site" && StepText(args, "reference") != null &&
                    !args.ContainsKey("item_type") && !args.ContainsKey("quest_fish") && !args.ContainsKey("finish_if_blocked"))
                {
                    // Both native operations resolve the same authenticated
                    // site witness. A different pond or catch goal stays distinct.
                    var reference = StepText(args, operation == "fish_at" ? "reference" : "site");
                    var quantity = args.TryGetValue("quantity", out var count) ? count : 0;
                    return PlanFingerprint(new[] { new CompanionTaskStep("fish_at", new Dictionary<string, object>
                        { ["destination"] = "site", ["reference"] = reference, ["quantity"] = quantity },
                        step.Repeat, step.Condition) });
                }
                return PlanFingerprint(new[] { new CompanionTaskStep(operation, args, step.Repeat, step.Condition) });
            }
        }

        private static bool UsesStepReference(CompanionTaskStep step) =>
            step.Arguments.Values.Any(IsReference) || step.Each.Any(binding => binding.Values.Any(IsReference)) ||
            step.Condition?.Arguments.Values.Any(IsReference) == true;

        private static bool IsReference(object value) => IsStepReference(value as string);

        private bool HasStageEffect(CompanionTaskStep step) => step.Operation != "move_to" &&
            (!taskOperations.TryGetValue(step.Operation, out var operation) || !operation.Observation);

        private int MatchGoalStages(ChatGoal goal, IReadOnlyList<CompanionTaskStep> steps)
        {
            int stage = goal.NextStage;
            int offset = 0;
            bool usesStageReferences = goal.Stages.Skip(stage).Any(requirement => requirement.Options[0].Any(UsesStepReference));
            while (stage < goal.Stages.Count && offset < steps.Count)
            {
                var requirement = goal.Stages[stage].Options[0];
                int length = 0;
                for (int count = 1; count <= steps.Count - offset; count++)
                {
                    if (usesStageReferences && count != requirement.Count) continue;
                    if (!PreservesStageRequirements(requirement, steps.Skip(offset).Take(count).ToArray(), goal.Permission)) continue;
                    length = count;
                    break;
                }
                if (length == 0) return 0;
                offset += length;
                stage++;
            }
            return offset == steps.Count ? stage - goal.NextStage : 0;
        }
    }
}
