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
            var prior = CurrentChatGoal(run);
            if (!ChatFields(args, "intent", "subject", "evidence", "requirements", "forbid_wormhole", "goal_id") ||
                !ChatString(args, "subject", 96, out string subject) || !revision && String.IsNullOrWhiteSpace(subject) ||
                !ChatString(args, "evidence", MaxChatText, out string evidence) ||
                evidence != null && !run.Authority.ContainsRaw(evidence) ||
                !ChatBool(args, "forbid_wormhole", out bool? forbid) ||
                !ChatString(args, "goal_id", 36, out var goalId) ||
                !TryReadGoalRequirements(args, run, revision ? prior : null, out var requirements))
            { RejectChatTool(command, "请提供已明确委托的目标，以及有序、已登记的要求和能力参数。"); return; }
            if (revision && (run.Semantics?.Act != "revise" || prior == null || prior.Cancelled ||
                !Guid.TryParse(goalId, out var expected) || expected != prior.Id || run.GoalAtSend != expected ||
                prior.Version != run.GoalVersionAtSend || run.Conversation.ControlEpoch != run.StartingControlEpoch ||
                !taskLedger.TryGetValue(prior.TaskId, out var oldJob) || !oldJob.Active && HasUnsettledResource(oldJob)))
            { RejectChatTool(command, "原目标已变化，或已结束的资源操作尚缺原版回执。"); return; }
            if (revision)
            {
                var permission = run.Semantics;
                // The native travel write owns a separate authorization and
                // may still fail at the current route. Committing the stages
                // here would spend the turn before that write can be made.
                if (permission.Travel.HasValue || permission.ClearSourcePylon || permission.ClearDestinationPylon ||
                    permission.WormholePermission == "allow" || permission.WormholePermission == "forbid" && !prior.ForbidWormhole)
                {
                    RejectChatTool(command, "当前线路与未受理要求需要分别提交。已有任务和后续要求继续。",
                        code: "mixed_goal_revision");
                    return;
                }
                bool prohibitsWormhole = run.Authority.ForbidsWormhole || permission.WormholePermission == "forbid";
                if (forbid == true && !prohibitsWormhole && !prior.ForbidWormhole)
                { RejectChatTool(command, "当前改令没有新增禁止虫洞的限制。原有任务继续。"); return; }
                ReviseFutureRequirement(command, prior, requirements, prohibitsWormhole);
                return;
            }
            if (goalId != null)
            { RejectChatTool(command, "新委托不使用已有目标编号。"); return; }

            var basis = requirements.SelectMany(stage => stage.Options[0]).ToArray();
            if (!PlayerAllowsPlan(run, basis))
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
                    if (!PlayerAllowsPlan(run, variant))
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
                    if (!TryProjectStage(stage, option, 0, referencedSlots, goal, new int?[option.Count], out int end) ||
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
            if (goal.Stages == null)
            { RejectChatTool(command, "请按现有编号指定尚未受理的后续要求。"); return; }
            var stages = goal.Stages.ToArray();
            var pending = change.Select(stage => (Stage: stage, Index: Array.FindIndex(stages, current => current.Id == stage.Id)))
                .OrderBy(row => row.Index).ToArray();
            if (pending.Any(row => row.Index < goal.NextStage + goal.AdmittedStages))
            { RejectChatTool(command, "有指定要求已经受理或不存在，原有任务继续。"); return; }
            var referencedSlots = ReferencedGoalSlots(goal);
            var changedEffects = new List<CompanionTaskStep>();
            bool changedMethod = false;
            foreach (var row in pending)
            {
                var original = stages[row.Index];
                if (!TryReviseFutureStage(goal, original, row.Stage, referencedSlots, changedEffects, out string denial))
                { RejectChatTool(command, denial); return; }
                changedMethod |= original.Options.Length != row.Stage.Options.Length ||
                    !original.Options.Zip(row.Stage.Options, SameNativeAttempt).All(same => same);
                stages[row.Index] = row.Stage;
            }
            // Only the actual differences consume the new message. Every sealed
            // effect must be applied once, in order, before changing the goal.
            if (!PlayerAllowsPlan(run, changedEffects) || run.Semantics.Effects.Zip(changedEffects, (grant, step) =>
                (grant.SourceAuthority ?? run.Authority).GroundsFutureFinish(step.Operation, revision: true)).Any(grounded => !grounded))
            { RejectChatTool(command, "调整须按顺序落实本条消息明确改变的全部效果；原有任务继续。"); return; }
            if (!changedMethod && (!prohibit || goal.ForbidWormhole))
            { RejectChatTool(command, "方案没有改变已登记的后续要求；原有任务继续。"); return; }
            prohibit |= goal.ForbidWormhole;
            if (prohibit && stages.Skip(goal.NextStage).SelectMany(stage => stage.Options).SelectMany(option => option).Any(WormholeStep))
            { RejectChatTool(command, "后续要求中仍有虫洞操作。请明确修改相应要求。"); return; }

            // Keep the admitted body work, its anchors and reservation ledger.
            goal.Stages = stages;
            goal.Version++;
            goal.ForbidWormhole = prohibit;
            goal.PlanPending = true;
            goal.PlanOrigins.Add((run.Id, run.PlayerText));
            run.Conversation.ControlEpoch++;
            run.RevisedGoal = true;
            run.Intent = GoalIntent.Revise;
            run.Goal = goal;
            MarkChatEffectAccepted(run);
            ReplyToGoal(command, "已更新后续要求「" + String.Join("、", pending.Select(row => row.Stage.Id)) + "」。当前已受理任务继续。", official: true);
        }

        private bool TryReviseFutureStage(ChatGoal goal, GoalRequirement original, GoalRequirement proposed,
            HashSet<int> referenced, List<CompanionTaskStep> changedEffects, out string denial)
        {
            denial = "这项调整丢失了原委托的地点、动作、数量或被引用的回执。请保留未明确改变的要求。";
            SortedDictionary<int, CompanionTaskStep> primary = null;
            foreach (var option in proposed.Options)
            {
                var replacements = new SortedDictionary<int, CompanionTaskStep>();
                if (!TryProjectOutputs(original.OutputBasis, index => original.FirstSlot + index, option, 0, referenced,
                    goal, new int?[option.Count], out int end, ReplaceFinish) || option.Skip(end).Any(step => !IsGoalObservation(step)))
                    return false;
                if (primary == null) primary = replacements;
                else if (primary.Count != replacements.Count || primary.Any(pair =>
                    !replacements.TryGetValue(pair.Key, out var alternative) || !SameTaskEffect(pair.Value, alternative)))
                { denial = "每个候选方案都须落实同一组已明确更改的效果。"; return false; }
                if (!goal.Permission.Plan(option, out var cost, declared: true, staged: true, player: goal.PlayerPermission))
                { denial = cost.Denial ?? "此修改超出原委托的地点或资源权限。"; return false; }

                bool ReplaceFinish(int index, CompanionTaskStep offered)
                {
                    var expected = original.OutputBasis[index];
                    if (!SimpleFinish(expected) || !SimpleFinish(offered) || expected.Operation == offered.Operation) return false;
                    replacements.Add(index, offered);
                    return true;
                }
            }
            changedEffects.AddRange(primary.Values);
            proposed.FirstSlot = original.FirstSlot;
            proposed.OutputBasis = original.OutputBasis.Select((step, index) =>
                primary.TryGetValue(index, out var replacement) ? replacement : step).ToArray();
            return true;
        }

        private static bool SimpleFinish(CompanionTaskStep step) => (step.Operation == "stand_by" || step.Operation == "follow_owner") &&
            step.Arguments.Count == 0 && step.Each.Count == 0 && step.Repeat == 1 && step.Condition == null;

        private bool TryReadGoalRequirements(IReadOnlyDictionary<string, object> args, ChatRun run, ChatGoal preservedGoal,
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
                    !ReadTaskSteps(requirement, out var proposal) || !BindChatFishingEffects(run, proposal, out var primary, out _, preservedGoal) ||
                    !ValidateTaskSteps(primary, 0, out _))
                    return false;
                var options = new List<IReadOnlyList<CompanionTaskStep>> { primary };
                if (requirement.TryGetValue("alternatives", out var alternatives))
                {
                    if (!(alternatives is IReadOnlyList<object> listOfPlans) || listOfPlans.Count > 3) return false;
                    foreach (var alternative in listOfPlans)
                    {
                        if (!ReadTaskSteps(new Dictionary<string, object> { ["steps"] = alternative }, out var proposalOption) ||
                            !BindChatFishingEffects(run, proposalOption, out var option, out _, preservedGoal) ||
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
            taskOperations.TryGetValue(step.Operation, out var operation) && operation.Observation ||
            step.Operation == "investigate_site" && StepText(step.Arguments, "finish") == "observe";

        private bool PreservesStageRequirements(IReadOnlyList<CompanionTaskStep> required, IReadOnlyList<CompanionTaskStep> option,
            ChatGoal goal)
        {
            var referenced = goal.Stages == null ? new HashSet<int>() : ReferencedGoalSlots(goal);
            // Stable slot validation is repeated with the actual admitted map
            // when replacing an already-running remainder. Here compare effects.
            return required.Count != 0 && TryProjectOutputs(required, _ => null, option, 0, referenced,
                goal, new int?[option.Count], out int end) && option.Skip(end).All(IsGoalObservation);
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

        private static CompanionTaskStep EffectOnly(CompanionTaskStep step, ChatGoal goal)
        {
                // The replaceable method carries the detailed native arguments.
                // These projections describe the effect both methods must deliver.
                if (step.Each.Count != 0) return step;
                var permission = goal.Permission;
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
                    (args.ContainsKey("biome") || args.ContainsKey("liquid")) &&
                    !FixedFishingReference(goal, StepText(args, "site")))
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

        private static bool FixedFishingReference(ChatGoal goal, string reference) =>
            reference != null && (reference == goal.ChosenSite ||
                goal.PlayerPermission?.Effects.Any(grant => StepText(grant.Scope, "reference") == reference) == true);

        private bool SameStageStep(CompanionTaskStep expected, CompanionTaskStep offered, ChatGoal goal, bool receiptNeeded)
        {
            if (SameTaskEffect(EffectOnly(expected, goal), EffectOnly(offered, goal))) return true;
            if (!RunsSiteFishing(expected) || !RunsSiteFishing(offered) || expected.Each.Count != 0 ||
                offered.Each.Count != 0 || expected.Repeat != offered.Repeat ||
                !MatchesEffectCondition(expected.Condition, offered.Condition) ||
                expected.Condition?.TimeoutTicks != offered.Condition?.TimeoutTicks ||
                !actors.TryGetValue(goal.Boundary.Profile, out var actor)) return false;
            var first = expected.Arguments;
            var second = offered.Arguments;
            int quantity = ChatSiteNumber(first, "quantity");
            int type = ChatSiteNumber(first, "item_type");
            if (quantity != ChatSiteNumber(second, "quantity") || type != ChatSiteNumber(second, "item_type") ||
                StepText(first, "finish_when") != StepText(second, "finish_when") ||
                !SameFlag(first, second, "quest_fish") || !SameFlag(first, second, "finish_if_blocked") ||
                receiptNeeded && expected.Operation != offered.Operation && (quantity <= 0 || type <= 0) ||
                !TryFishingStageSite(expected, actor, goal.Anchor, out var firstScope, out var firstReference) ||
                !TryFishingStageSite(offered, actor, goal.Anchor, out var secondScope, out var secondReference)) return false;
            if ((FixedFishingReference(goal, firstReference) || FixedFishingReference(goal, secondReference)) &&
                firstReference != secondReference) return false;
            return firstScope.Equals(secondScope);

            bool SameFlag(IReadOnlyDictionary<string, object> left, IReadOnlyDictionary<string, object> right, string field) =>
                (left.TryGetValue(field, out var a) && Equals(a, true)) == (right.TryGetValue(field, out var b) && Equals(b, true));
        }

        private bool TryFishingStageSite(CompanionTaskStep step, Actor actor, FishingAnchor anchor,
            out SiteSpec scope, out string reference)
        {
            scope = default;
            var args = step.Arguments;
            bool field = step.Operation == "investigate_site";
            reference = StepText(args, field ? "site" : "reference");
            if (reference != null)
            {
                if (!TryResolveSite(reference, actor, out var witness) || witness.Spec.Purpose != "fish") return false;
                scope = witness.Spec;
                return !field || TryChatSite(reference, actor, anchor, StepText(args, "biome"), StepText(args, "liquid"),
                    StepText(args, "purpose") ?? "fish", StepText(args, "relative_to"), StepText(args, "reference"), ChatSiteRadius(args));
            }
            return field && TrySiteSpec(actor, anchor, StepText(args, "biome"), StepText(args, "liquid"),
                StepText(args, "purpose") ?? "fish", StepText(args, "relative_to"), StepText(args, "reference"), ChatSiteRadius(args), out scope);
        }

        private static int ChatSiteNumber(IReadOnlyDictionary<string, object> args, string field) =>
            args.TryGetValue(field, out var raw) && raw is int number ? number : 0;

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

        private bool HasStageEffect(TaskJob job, ChatGoal goal, int stepIndex) =>
            !IsGoalObservation(job.Steps[stepIndex]) && !IsAuxiliaryApproach(job.Steps, stepIndex, goal.PlayerPermission);

        private int MatchGoalStages(ChatGoal goal, IReadOnlyList<CompanionTaskStep> steps, out IReadOnlyList<int?> outputSlots)
        {
            outputSlots = null;
            var slots = new int?[steps.Count];
            var referenced = ReferencedGoalSlots(goal);
            int stage = goal.NextStage;
            int cursor = 0;
            while (stage < goal.Stages.Count && cursor < steps.Count)
            {
                if (!TryProjectStage(goal.Stages[stage], steps, cursor, referenced, goal, slots, out int next)) break;
                cursor = next;
                stage++;
            }
            if (stage == goal.NextStage || steps.Skip(cursor).Any(step => !IsGoalObservation(step))) return 0;
            outputSlots = Array.AsReadOnly(slots);
            return stage - goal.NextStage;
        }

        private bool TryProjectStage(GoalRequirement stage, IReadOnlyList<CompanionTaskStep> steps, int start,
            HashSet<int> referenced, ChatGoal goal, int?[] slots, out int end) =>
            TryProjectOutputs(stage.OutputBasis, index => stage.FirstSlot + index, steps, start, referenced, goal, slots, out end);

        private bool TryProjectOutputs(IReadOnlyList<CompanionTaskStep> basis, Func<int, int?> basisSlot,
            IReadOnlyList<CompanionTaskStep> steps, int start, HashSet<int> referenced, ChatGoal goal,
            int?[] slots, out int end, Func<int, CompanionTaskStep, bool> replace = null)
        {
            end = start;
            bool observationOnly = basis.All(IsGoalObservation);
            for (int index = 0; index < basis.Count; index++)
            {
                var expected = basis[index];
                int? stableSlot = basisSlot(index);
                bool receiptNeeded = stableSlot.HasValue && referenced.Contains(stableSlot.Value);
                bool optional = !receiptNeeded && (IsGoalObservation(expected) && !observationOnly ||
                    IsAuxiliaryApproach(basis, index, goal.PlayerPermission));
                if (!optional)
                    while (end < steps.Count && (IsGoalObservation(steps[end]) ||
                        IsAuxiliaryApproach(steps, end, goal.PlayerPermission)) &&
                        !SameStageStep(expected, steps[end], goal, receiptNeeded)) end++;

                if (end < steps.Count && (SameStageStep(expected, steps[end], goal, receiptNeeded) ||
                    !receiptNeeded && replace?.Invoke(index, steps[end]) == true))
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
            if (goal.Stages == null) ReadInputs(goal.Requirements ?? Array.Empty<CompanionTaskStep>(), 0);
            else foreach (var stage in goal.Stages) ReadInputs(stage.OutputBasis, stage.FirstSlot);
            return result;

            void ReadInputs(IReadOnlyList<CompanionTaskStep> basis, int firstSlot)
            {
                for (int index = 0; index < basis.Count; index++)
                    foreach (var value in TaskStepInputs(basis[index]))
                        if (value is string text && IsStepReference(text))
                            result.Add(text == "$previous" ? firstSlot + index - 1 :
                                Int32.Parse(text.Substring(6), System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }
}
