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
            internal IReadOnlyList<CompanionTaskStep> OutputBasis;
            internal int FirstSlot;
        }

        private void InterpretGoalRequirements(ChatCommand command, bool revision)
        {
            var run = command.Run;
            if (!revision && run.RequiresSiteStandby)
            { RejectChatTool(command, SiteStandbyRegistrationRequired); return; }
            var args = command.Call.Arguments;
            if (!ChatFields(args, "intent", "subject", "evidence", "requirements", "forbid_wormhole", "goal_id") ||
                !ChatString(args, "subject", 96, out string subject) || !revision && String.IsNullOrWhiteSpace(subject) ||
                !ChatString(args, "evidence", MaxChatText, out string evidence) ||
                evidence != null && !run.Authority.ContainsRaw(evidence) ||
                !ChatBool(args, "forbid_wormhole", out bool? forbid) ||
                !ChatString(args, "goal_id", 36, out var goalId) ||
                !TryReadGoalRequirements(args, run, out var requirements))
            { RejectChatTool(command, "请提供已明确委托的目标，以及有序、已登记的要求和能力参数。"); return; }
            var prior = CurrentChatGoal(run);
            if (revision && (run.Semantics?.Act != "revise" || prior == null || prior.Cancelled ||
                !Guid.TryParse(goalId, out var expected) || expected != prior.Id || run.GoalAtSend != expected ||
                prior.Version != run.GoalVersionAtSend || run.Conversation.ControlEpoch != run.StartingControlEpoch ||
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
            if (!PlayerAllowsPlan(run, basis, complete: true))
            { RejectChatTool(command, "登记内容须保留原话中全部请求的效果及对象。"); return; }
            bool prohibit = forbid == true || run.Authority.ForbidsWormhole;
            if (!CompleteRequestedFinish(run.Authority, basis) ||
                prohibit && requirements.SelectMany(stage => stage.Options).SelectMany(plan => plan).Any(WormholeStep))
            { RejectChatTool(command, "登记内容遗漏了原委托的收尾，或选择了明确禁止的交通方式。"); return; }
            if (!AuthorizeChatPlan(run, basis, out var cost, out var anchor, declared: true))
            { RejectChatTool(command, cost.Denial ?? ChatAuthority.Denied); return; }
            if (!run.Authority.CompletesCraftRequirements(basis, cost))
            { RejectChatTool(command, "登记的步骤没有保留要求制作的完整数量。"); return; }
            for (int index = 0; index < requirements.Count; index++)
            {
                foreach (var alternative in requirements[index].Options.Skip(1))
                {
                    var variant = requirements.SelectMany((stage, slot) => slot == index ? alternative : stage.Options[0]).ToArray();
                    if (!PlayerAllowsPlan(run, variant, complete: true))
                    { RejectChatTool(command, "候选方案超出玩家已明确委托的效果或数量。"); return; }
                    if (!AuthorizeChatPlan(run, variant, out cost, out _, declared: true))
                    { RejectChatTool(command, cost.Denial ?? "候选路线超出原委托的权限。"); return; }
                }
            }
            var goal = new ChatGoal
            {
                Boundary = run.Boundary, MessageId = run.Id, Anchor = anchor, Subject = subject.Trim(),
                RawEvidence = run.PlayerText, Stages = requirements,
                Permission = run.Authority, PlayerPermission = run.Semantics, ForbidWormhole = prohibit,
                Progress = "已登记委托要求，游戏尚未受理计划。"
            };
            var referencedSlots = ReferencedGoalSlots(goal);
            foreach (var stage in requirements)
                foreach (var option in stage.Options)
                    if (!TryProjectStage(stage, option, 0, referencedSlots, goal.Permission, new int?[option.Count], out int end) ||
                        option.Skip(end).Any(step => !IsGoalObservation(step)))
                    {
                        RejectChatTool(command, "候选方案缺少后续要求依赖的原生回执。");
                        return;
                    }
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
            var originalStage = stages[index];
            var proposedStage = change[0];
            var referencedSlots = ReferencedGoalSlots(goal);
            bool replacesEffect = false;
            foreach (var option in change[0].Options)
            {
                var original = stages[index].Options[0];
                bool sameEffect = PreservesStageRequirements(original, option, goal.Permission);
                if (!sameEffect && !(SimpleFinish(original.Last()) && SimpleFinish(option.Last()) && original.Last().Operation != option.Last().Operation &&
                      run.Semantics.Allows(option.Last().Operation, option.Last().Arguments) &&
                      run.Authority.GroundsFutureFinish(option.Last().Operation) &&
                      PreservesStageRequirements(original.Take(original.Count - 1).Append(option.Last()).ToArray(), option, goal.Permission)))
                { RejectChatTool(command, "这项调整丢失了原委托的地点、动作或数量。请保留未明确改变的要求。"); return; }
                replacesEffect |= !sameEffect;
                // Unchanged production effects keep the original grant. The revision only
                // adds read-only prep or explicitly changes a resource-free finish.
                if (!goal.Permission.Plan(option, out var revisedCost, declared: true, staged: true, player: goal.PlayerPermission))
                { RejectChatTool(command, revisedCost.Denial ?? "此修改超出原委托的地点或资源权限。"); return; }
            }
            proposedStage.FirstSlot = originalStage.FirstSlot;
            proposedStage.OutputBasis = originalStage.OutputBasis;
            if (replacesEffect)
            {
                int lastSlot = originalStage.FirstSlot + originalStage.OutputBasis.Count - 1;
                if (referencedSlots.Contains(lastSlot))
                { RejectChatTool(command, "后面的要求仍依赖原先的收尾回执。"); return; }
                proposedStage.OutputBasis = originalStage.OutputBasis.Take(originalStage.OutputBasis.Count - 1)
                    .Append(proposedStage.Options[0].Last()).ToArray();
            }
            foreach (var option in proposedStage.Options)
                if (!TryProjectStage(proposedStage, option, 0, referencedSlots, goal.Permission, new int?[option.Count], out int end) ||
                    option.Skip(end).Any(step => !IsGoalObservation(step)))
                { RejectChatTool(command, "后面的要求还引用这一步的结果，请保留对应的原版回执。"); return; }
            stages[index] = proposedStage;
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
            int slot = 0;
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
                            !ValidateTaskSteps(option, 0, out _)) return false;
                        options.Add(option);
                    }
                }
                result.Add(new GoalRequirement
                {
                    Id = id, Options = options.ToArray(),
                    OutputBasis = primary, FirstSlot = slot
                });
                slot += primary.Count;
            }
            requirements = result;
            return true;
        }

        private bool IsGoalObservation(CompanionTaskStep step) =>
            taskOperations.TryGetValue(step.Operation, out var operation) && operation.Observation;

        private bool PreservesStageRequirements(IReadOnlyList<CompanionTaskStep> required, IReadOnlyList<CompanionTaskStep> option,
            ChatAuthority permission, bool keepOutputSlots = false)
        {
            // Read-only preparation is optional unless it occupies a slot
            // consumed by a planned native receipt reference.
            bool usesStepReference = keepOutputSlots || required.All(IsGoalObservation);
            var requiredEffects = usesStepReference ? required : required.Where(step => !IsGoalObservation(step)).ToArray();
            var proposedEffects = usesStepReference ? option : option.Where(step => !IsGoalObservation(step)).ToArray();
            return requiredEffects.Count != 0 && requiredEffects.Count == proposedEffects.Count &&
                requiredEffects.Zip(proposedEffects, (left, right) =>
                    SameTaskEffect(EffectOnly(left, permission), EffectOnly(right, permission))).All(same => same);
        }

        private static bool SameTaskEffect(CompanionTaskStep left, CompanionTaskStep right)
        {
            if (left.Operation != right.Operation || left.Repeat != right.Repeat || !SameArguments(left.Arguments, right.Arguments) ||
                left.Each.Count != right.Each.Count || !left.Each.Zip(right.Each, SameArguments).All(same => same))
                return false;
            var first = left.Condition;
            var second = right.Condition;
            return first == null || second == null ? first == second :
                first.Observation == second.Observation && first.Expected == second.Expected && first.Wait == second.Wait &&
                first.TimeoutTicks == second.TimeoutTicks && SameArguments(first.Arguments, second.Arguments);
        }

        private static bool SameArguments(IReadOnlyDictionary<string, object> left, IReadOnlyDictionary<string, object> right) =>
            left.Count == right.Count && left.All(field => right.TryGetValue(field.Key, out var value) && Equals(value, field.Value));

        private static CompanionTaskStep EffectOnly(CompanionTaskStep step, ChatAuthority permission)
        {
                // The replaceable method carries the detailed native arguments.
                // These projections describe the effect both methods must deliver.
                if (step.Each.Count != 0) return step;
                string operation = step.Operation;
                if (permission?.SpawnDestination == "world" && !permission.NamesSpawnMethod && step.Repeat == 1 &&
                    (operation == "move_to" && StepText(step.Arguments, "destination") == "world_spawn" ||
                     operation == "return_to_spawn" && StepText(step.Arguments, "destination") == "world"))
                    return new CompanionTaskStep("return_to_spawn", new Dictionary<string, object>
                        { ["destination"] = "world" }, 1, step.Condition);
                string methodField = operation == "craft_item" ? "recipe_id" :
                    operation == "mine_area" && permission?.NamesMethod(step) == false ||
                    operation == "return_to_spawn" && permission?.NamesSpawnMethod == false ? "item_type" : null;
                var args = step.Arguments.Where(pair => pair.Key != methodField &&
                    (operation != "mine_area" || pair.Key != "effect_evidence" && pair.Key != "scope_evidence" && pair.Key != "material_evidence"))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                if (operation == "investigate_site" && StepText(args, "finish") == "fish" &&
                    (args.ContainsKey("biome") || args.ContainsKey("liquid")))
                    args.Remove("site");
                else if (operation == "investigate_site" && StepText(args, "finish") == "fish" && StepText(args, "site") != null &&
                    !args.ContainsKey("item_type") && !args.ContainsKey("finish_if_blocked") ||
                    operation == "fish_at" && StepText(args, "destination") == "site" && StepText(args, "reference") != null &&
                    !args.ContainsKey("item_type") && !args.ContainsKey("quest_fish") && !args.ContainsKey("finish_if_blocked"))
                {
                    // These operations resolve the same authenticated site witness.
                    // A different pond or catch goal stays distinct.
                    var reference = StepText(args, operation == "fish_at" ? "reference" : "site");
                    var quantity = args.TryGetValue("quantity", out var count) ? count : 0;
                    return new CompanionTaskStep("fish_at", new Dictionary<string, object>
                        { ["destination"] = "site", ["reference"] = reference, ["quantity"] = quantity }, step.Repeat, step.Condition);
                }
                return new CompanionTaskStep(operation, args, step.Repeat, step.Condition);
        }

        private static bool SameNativeAttempt(IReadOnlyList<CompanionTaskStep> left, IReadOnlyList<CompanionTaskStep> right)
        {
            if (left.Count != right.Count) return false;
            for (int index = 0; index < left.Count; index++)
            {
                if (!SameTaskEffect(left[index], right[index])) return false;
            }
            return true;
        }

        private static bool UsesStepReference(CompanionTaskStep step) =>
            step.Arguments.Values.Any(IsReference) || step.Each.Any(binding => binding.Values.Any(IsReference)) ||
            step.Condition?.Arguments.Values.Any(IsReference) == true;

        private static bool IsReference(object value) => IsStepReference(value as string);

        private bool HasStageEffect(CompanionTaskStep step) => step.Operation != "move_to" &&
            (!taskOperations.TryGetValue(step.Operation, out var operation) || !operation.Observation);

        private int MatchGoalStages(ChatGoal goal, IReadOnlyList<CompanionTaskStep> steps, out IReadOnlyList<int?> outputSlots)
        {
            outputSlots = null;
            var slots = new int?[steps.Count];
            var referenced = ReferencedGoalSlots(goal);
            int stage = goal.NextStage;
            int cursor = 0;
            while (stage < goal.Stages.Count && cursor < steps.Count)
            {
                if (!TryProjectStage(goal.Stages[stage], steps, cursor, referenced, goal.Permission, slots, out int next)) break;
                cursor = next;
                stage++;
            }
            if (stage == goal.NextStage || steps.Skip(cursor).Any(step => !IsGoalObservation(step))) return 0;
            outputSlots = Array.AsReadOnly(slots);
            return stage - goal.NextStage;
        }

        private bool TryProjectStage(GoalRequirement stage, IReadOnlyList<CompanionTaskStep> steps, int start,
            HashSet<int> referenced, ChatAuthority permission, int?[] slots, out int end) =>
            TryProjectOutputs(stage.OutputBasis, index => stage.FirstSlot + index, steps, start, referenced, permission, slots, out end);

        private bool TryProjectOutputs(IReadOnlyList<CompanionTaskStep> basis, Func<int, int?> basisSlot,
            IReadOnlyList<CompanionTaskStep> steps, int start, HashSet<int> referenced, ChatAuthority permission,
            int?[] slots, out int end)
        {
            end = start;
            bool observationOnly = basis.All(IsGoalObservation);
            for (int index = 0; index < basis.Count; index++)
            {
                var expected = basis[index];
                int? stableSlot = basisSlot(index);
                bool optional = IsGoalObservation(expected) && (!stableSlot.HasValue ||
                    !observationOnly && !referenced.Contains(stableSlot.Value));
                var effect = EffectOnly(expected, permission);
                if (!optional)
                    while (end < steps.Count && IsGoalObservation(steps[end]) &&
                        !SameTaskEffect(effect, EffectOnly(steps[end], permission))) end++;

                if (end < steps.Count && SameTaskEffect(effect, EffectOnly(steps[end], permission)))
                {
                    slots[end++] = stableSlot;
                    continue;
                }
                if (!optional)
                {
                    for (int filled = start; filled < end; filled++) slots[filled] = null;
                    return false;
                }
            }
            return true;
        }

        private static HashSet<int> ReferencedGoalSlots(ChatGoal goal)
        {
            var result = new HashSet<int>();
            foreach (var stage in goal.Stages)
                for (int index = 0; index < stage.OutputBasis.Count; index++)
                    foreach (var value in TaskStepInputs(stage.OutputBasis[index]))
                        if (value is string text && IsStepReference(text))
                            result.Add(text == "$previous" ? stage.FirstSlot + index - 1 : Int32.Parse(text.Substring(6), System.Globalization.CultureInfo.InvariantCulture));
            return result;
        }
    }
}
