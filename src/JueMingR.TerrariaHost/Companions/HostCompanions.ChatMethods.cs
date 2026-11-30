using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using JueMingR.Platform.Llm;
using JueMingR.Platform.Companions;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private const string GoalTravelModes = "{\"type\":\"string\",\"enum\":[\"auto\",\"required_pylon\",\"preferred_pylon\",\"forbidden_pylon\",\"walk\"]}";
        private static LlmToolDefinition GoalTravelTool => ChatTool("revise_goal_travel",
            "更新已受理目标的交通办法，保留同一 GoalId、阶段、地点、完成量、收尾和原生回执。" +
            "required_pylon 确实必须走晶塔；preferred_pylon 优先比较晶塔；forbidden_pylon 继续用其他合法路线；walk 只走陆路；auto 恢复自动。" +
            "source_pylon 和 destination_pylon 可省略以保留已有指定塔，缺省的塔由游戏选择。指定时先用 find_game 的 observe_travel 核实真实引用。" +
            "如果玩家只修改虫洞禁用状态，照填当前 mode，省略晶塔引用。" +
            "前台先判读玩家对当前目标的改法，后台使用已有许可与实时事实。",
            "\"goal_id\":{\"type\":\"string\"},\"mode\":" + GoalTravelModes + "," +
            "\"source_pylon\":{\"type\":\"string\"},\"destination_pylon\":{\"type\":\"string\"}",
            ",\"required\":[\"goal_id\",\"mode\"]");

        private static LlmToolDefinition GoalWormholeTool => ChatTool("recall_via_owner",
            "按玩家明确授权使用一次虫洞药水，队友传到玩家身边。独立召回省略 goal_id；" +
            "玩家明确要求先到他身边再继续当前委托时填原 GoalId，原委托条件和完成量保留。" +
            "玩家另要求结束旧工作才传 end_old_work=true。以原版消耗和抵达回执核对结果。",
            "\"goal_id\":{\"type\":\"string\"},\"end_old_work\":{\"type\":\"boolean\"}");

        private static bool TryGoalTravelMethod(string mode, out CompanionTravelMethod method)
        {
            switch (mode)
            {
                case "required_pylon": method = CompanionTravelMethod.RequirePylon; return true;
                case "preferred_pylon": method = CompanionTravelMethod.PreferPylon; return true;
                case "forbidden_pylon": method = CompanionTravelMethod.ForbidPylon; return true;
                case "walk": method = CompanionTravelMethod.Walk; return true;
                case "auto":
                case null: method = CompanionTravelMethod.Automatic; return true;
                default: method = default; return false;
            }
        }

        private void ObserveChatTravel(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            if (!ChatFields(command.Call.Arguments))
            { RejectChatTool(command, "交通观察不需要参数。"); return; }
            var goal = run.ResumeGoal ?? CurrentChatGoal(run);
            var fact = new List<string>();
            var lines = new List<string>
            {
                goal == null ? "当前没有已受理目标。" : "目标 " + goal.Id.ToString("N") + " / " + goal.Version +
                    "；当前方法 " + goal.TravelMethod + "；" + ExplainChatGoal(run, goal),
                "晶塔清单（按当前世界的身份登记。接驳和原版传送资格由实际路线与原版提交核实）："
            };
            if (goal != null && taskLedger.TryGetValue(goal.TaskId, out var current))
            {
                var last = current.Receipts.LastOrDefault();
                fact.Add(goal.Id.ToString("N") + ":" + goal.Version + ":" + current.Cursor + ":" + current.State +
                    ":" + last?.Reason + ":" + last?.AttemptId + ":" + last?.Completed);
                lines.Insert(1, "已指定出发塔：" + PylonAt(goal.SourcePylon) + "，到达塔：" + PylonAt(goal.DestinationPylon) +
                    (goal.ForbidWormhole ? "，当前目标禁止虫洞。" : "。"));
            }
            if (actor.TaskTravel is TaskTravel travel)
            {
                var navigator = actor.Behavior.Navigator;
                var route = navigator.ReadTaskProgress(travel.Feet);
                lines.Add("接驳：" + route.QueryStatus + "，等待：" + route.Waiting + "，阻碍：" + route.Scope +
                    "，候选晶塔边：" + navigator.PylonCandidates + "，原版晶塔抵达回执：" + navigator.PylonConfirmed);
                fact.Add(route.StageTarget.ToTileCoordinates() + ":" + route.QueryStatus + ":" + route.Waiting + ":" +
                    route.Scope + ":" + navigator.PylonCandidates + ":" + navigator.PylonConfirmed);
            }
            int turn = Volatile.Read(ref run.Progress)?.ModelTurns ?? 0;
            int count = 0;
            var pylons = Main.PylonSystem?.Pylons;
            if (pylons != null)
                foreach (var pylon in pylons)
                {
                    var point = new Point(pylon.PositionInTiles.X, pylon.PositionInTiles.Y);
                    string reference = PylonTaskReference(pylon);
                    count++;
                    // A fresh snapshot cannot erase already delivered evidence.
                    // Admission still checks the tower against live registration.
                    if (!run.ObservedPylons.ContainsKey(reference)) run.ObservedPylons.Add(reference, turn);
                    bool loaded = CompanionNativeContact.Loaded(point.X, point.Y);
                    fact.Add(reference + ":" + loaded);
                    lines.Add(PylonTaskName(pylon) + "，引用 " + reference + "，位置 " + point.X + "," + point.Y +
                        (loaded ? "，局部地形已加载" : "，局部地形待加载") +
                        (Vector2.DistanceSquared(actor.Body.Center, pylon.PositionInTiles.ToWorldCoordinates()) < 128f * 128f ? "，身体在附近" : ""));
                }
            if (count == 0) lines.Add("当前没有已登记晶塔。");
            CompleteCapabilityQuery(command, "travel-observation", String.Join("\n", lines),
                "已查看目标交通与登记的晶塔。", String.Join("\n", fact.OrderBy(row => row, StringComparer.Ordinal)));

            string PylonAt(Point? point)
            {
                if (!point.HasValue) return "未指定";
                var registered = Main.PylonSystem?.Pylons;
                if (registered != null)
                    foreach (var pylon in registered)
                        if (pylon.PositionInTiles.X == point.Value.X && pylon.PositionInTiles.Y == point.Value.Y)
                            return PylonTaskName(pylon);
                return "原指定塔当前未登记";
            }
        }

        private bool ResolveGoalPylon(ChatRun run, string reference, out Point? point)
        {
            point = null;
            if (reference == null) return true;
            if (!PylonReferenceDelivered(run, reference) || Main.PylonSystem?.Pylons == null) return false;
            foreach (var pylon in Main.PylonSystem.Pylons)
                if (PylonTaskReference(pylon) == reference)
                {
                    point = new Point(pylon.PositionInTiles.X, pylon.PositionInTiles.Y);
                    return true;
                }
            return false;
        }

        private bool ResolveNamedGoalPylon(ChatRun run, string name, string reference, out Point? point)
        {
            if (name == null) return ResolveGoalPylon(run, reference, out point);
            point = null;
            var pylons = Main.PylonSystem?.Pylons;
            if (pylons == null) return false;
            string matched = null;
            foreach (var pylon in pylons)
            {
                string id = PylonTaskReference(pylon);
                if (reference != null && id != reference) continue;
                if (!String.Equals(PylonTaskName(pylon), name, StringComparison.OrdinalIgnoreCase) &&
                    !PylonChineseName(pylon.TypeOfPylon).Split(' ').Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (point.HasValue) return false;
                point = new Point(pylon.PositionInTiles.X, pylon.PositionInTiles.Y);
                matched = id;
            }
            return matched != null && PylonReferenceDelivered(run, matched);
        }

        private static bool PylonReferenceDelivered(ChatRun run, string reference) =>
            run.ObservedPylons.TryGetValue(reference, out int observedAt) &&
            observedAt < (Volatile.Read(ref run.Progress)?.ModelTurns ?? 0);

        private static bool SealsTravelOnlyRevision(PlayerSemantics permission) =>
            permission?.Act == "revise" && permission.Effects.Count == 0;

        private string SealedPylonTravelHint(ChatRun run)
        {
            var permission = run.Semantics;
            if (!SealsTravelOnlyRevision(permission) || permission.Travel != CompanionTravelMethod.RequirePylon &&
                permission.Travel != CompanionTravelMethod.PreferPylon || permission.SourcePylonName == null ||
                permission.DestinationPylonName == null) return null;
            var chat = run.Conversation;
            var goal = chat.Goal;
            if (goal == null || goal.Id != run.GoalAtSend || goal.Version != run.GoalVersionAtSend ||
                goal.TaskId != run.GoalTaskAtSend || chat.ControlEpoch != run.StartingControlEpoch || goal.PlanningPaused ||
                !HasLiveGoal(chat) || !taskLedger.TryGetValue(goal.TaskId, out var job) || job.View.StepIndex != run.GoalCursorAtSend ||
                !actors.TryGetValue(run.Boundary.Profile, out var actor) || actor.Generation != job.Identity.Activation ||
                job.Paused || HasUnsettledResource(job) || TravelChangeUnavailable(actor, job) != null) return null;

            return "本条消息已封存两座指定晶塔。先用 find_game 的 kind=observe、operation=observe_travel 核实它们，" +
                "再用 revise_goal_travel 更新原目标，分别填已核实的 source_pylon 和 destination_pylon。";
        }

        private void ReviseGoalTravel(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var chat = run.Conversation;
            var args = command.Call.Arguments;
            var goal = chat.Goal;
            if (!ChatFields(args, "goal_id", "mode", "source_pylon", "destination_pylon") ||
                !ChatString(args, "goal_id", 36, out var id) || !Guid.TryParse(id, out var target) ||
                !ChatString(args, "mode", 24, out var mode) || mode == null || !TryGoalTravelMethod(mode, out var method) ||
                !ChatString(args, "source_pylon", 64, out var entry) || !ChatString(args, "destination_pylon", 64, out var exit))
            { RejectChatTool(command, "请提供当前目标编号和交通方法。"); return; }
            if (goal == null || goal.Id != target || !HasLiveGoal(chat) || goal.PlanningPaused ||
                run.StartingControlEpoch != chat.ControlEpoch ||
                (run.ResumeGoal == null ? run.GoalAtSend != goal.Id || run.GoalVersionAtSend != goal.Version :
                    !GoalPlanCurrent(run)) ||
                !taskLedger.TryGetValue(goal.TaskId, out var job) || actor.Generation != job.Identity.Activation)
            { RejectChatTool(command, "当前目标或身体控制已变化。请查询当前任务后再比较方法。", code: "goal_stale"); return; }
            if (run.ResumeGoal == null && (run.GoalTaskAtSend != job.Id || run.GoalCursorAtSend != job.View.StepIndex))
            { RejectChatTool(command, "实际工作阶段已变化。\n" + FormatTask(job.View), code: "goal_stale"); return; }
            var permission = run.Semantics;
            string wormhole = permission?.WormholePermission;
            bool clearsPylon = permission?.ClearSourcePylon == true || permission?.ClearDestinationPylon == true;
            bool restrictionOnly = run.ResumeGoal == null && wormhole != null && permission.Travel == null &&
                !clearsPylon && method == goal.TravelMethod && entry == null && exit == null;
            bool forbidWormhole = wormhole == null ? goal.ForbidWormhole : wormhole == "forbid" || run.Authority.ForbidsWormhole;
            bool fixedTravel = goal.TravelMethod == CompanionTravelMethod.RequirePylon ||
                goal.TravelMethod == CompanionTravelMethod.ForbidPylon || goal.TravelMethod == CompanionTravelMethod.Walk;
            bool authorized = run.ResumeGoal == null ? SealsTravelOnlyRevision(permission) &&
                (permission.Travel == method || restrictionOnly || clearsPylon && permission.Travel == null && method == goal.TravelMethod) : !fixedTravel ||
                goal.TravelMethod == method && entry == null && exit == null;
            if (!authorized)
            { RejectChatTool(command, "这项改法超出该目标现有的交通许可。原有任务继续。"); return; }
            bool usingPylon = method == CompanionTravelMethod.RequirePylon || method == CompanionTravelMethod.PreferPylon;
            if ((!usingPylon && (entry != null || exit != null)) ||
                permission?.ClearSourcePylon == true && entry != null || permission?.ClearDestinationPylon == true && exit != null ||
                !ResolveNamedGoalPylon(run, run.Semantics?.SourcePylonName, entry, out var from) ||
                !ResolveNamedGoalPylon(run, run.Semantics?.DestinationPylonName, exit, out var to))
            { RejectChatTool(command, "该晶塔引用尚未由本轮现场观察核实，或已经失效。请先查 observe_travel；原有任务继续。", code: "travel_reference"); return; }
            if (goal.SourcePylon.HasValue && from.HasValue && from != goal.SourcePylon && permission?.SourcePylonName == null ||
                goal.DestinationPylon.HasValue && to.HasValue && to != goal.DestinationPylon && permission?.DestinationPylonName == null)
            { RejectChatTool(command, "须保留还未撤回的出发或到达晶塔。原有任务继续。", code: "travel_restriction"); return; }
            from = permission?.ClearSourcePylon == true ? null : from ?? goal.SourcePylon;
            to = permission?.ClearDestinationPylon == true ? null : to ?? goal.DestinationPylon;
            if (from.HasValue && from == to)
            { RejectChatTool(command, "出发与抵达不能使用同一座晶塔。请先核实指定的晶塔。", code: "travel_reference"); return; }
            string travelUnavailable = restrictionOnly ? null : TravelChangeUnavailable(actor, job);
            if (travelUnavailable != null)
            { RejectChatTool(command, travelUnavailable + "\n" + FormatTask(job.View), code: "travel_finished"); return; }
            var navigator = actor.Behavior.Navigator;
            if (!restrictionOnly && method == CompanionTravelMethod.RequirePylon &&
                navigator.HasTaskPylonReceipt(job.Id, null, null) && !navigator.HasTaskPylonReceipt(job.Id, from, to))
            { RejectChatTool(command, "当前路段已完成一次原版晶塔传送，原来的抵达记录与后续接驳继续。", code: "travel_finished"); return; }
            if (goal.TravelMethod == method && goal.SourcePylon == from && goal.DestinationPylon == to && goal.ForbidWormhole == forbidWormhole)
            { ReplyToGoal(command, "当前目标已采用该交通方案。\n" + FormatTask(job.View), repeated: true); return; }
            if (RejectRepeatedChatWrite(command)) return;
            if (HasUnsettledResource(job) || job.Paused || actor.TaskWork != null && actor.TaskWork != job)
            { RejectChatTool(command, "当前已受理工作暂不能改法。\n" + FormatTask(job.View), code: "goal_waiting"); return; }
            if (!job.Active && !restrictionOnly)
            {
                if (!RestartExhaustedRoute(run, goal, job, method, from, to, out var snapshot))
                { RejectChatTool(command, "当前未留下可以继续的路线与作业条件。\n" + FormatTask(job.View)); return; }
                job = taskLedger[snapshot.TaskId];
            }

            // Mutate the live method only after validation. The native job,
            // existing control and all accumulated outcomes retain identity.
            goal.TravelMethod = job.TravelMethod = method;
            goal.SourcePylon = job.SourcePylon = from;
            goal.DestinationPylon = job.DestinationPylon = to;
            goal.ForbidWormhole = job.ForbidWormhole = forbidWormhole;
            ++goal.Version;
            ++chat.ControlEpoch;
            if (run.ResumeGoal == null)
            {
                goal.PlanOrigins.Add((run.Id, run.PlayerText));
                goal.DiagnosticPlanningCount = 0;
            }
            if (!restrictionOnly) ApplyTaskTravelMethod(actor, job);
            run.RevisedGoal = true;
            MarkChatEffectAccepted(run);
            ReplyToGoal(command, "已受理当前目标的交通改法。是否能接驳、使用晶塔和抵达，将按游戏实际回执更新。\n" +
                FormatTask(job.View), official: true);
        }

        private bool RestartExhaustedRoute(ChatRun run, ChatGoal goal, TaskJob job, CompanionTravelMethod method,
            Point? source, Point? destination, out CompanionTaskSnapshot snapshot)
        {
            snapshot = null;
            if (!BlocksGoal(job) || HasFutureStage(goal, job)) return false;
            var remaining = RemainingGoalPlan(job, goal);
            if (remaining == null || remaining.Count == 0 || !CanChangeTravel(remaining[0])) return false;

            // The proposal only changes travel. Resume the host-computed
            // remainder with the original account, stages and output slots.
            var priorReceipts = GoalOutputSlots(job, job.Cursor);
            var priorAdjacent = PreviousGoalReceipt(job, job.Cursor);
            var outputSlots = job.GoalOutputMap == null ? null : MapRemainingGoalOutputs(goal, job, remaining, remaining);
            int offset = job.GoalStepOffset + job.Cursor;
            if ((job.GoalOutputMap != null && outputSlots == null) ||
                !ReferencesEarlierGoalSteps(remaining, offset, outputSlots, priorReceipts, UsableGoalOutput(priorAdjacent))) return false;
            var fixedSites = FixedGoalSiteReferences(goal, remaining);
            if (fixedSites != null && (!actors.TryGetValue(run.Boundary.Profile, out var actor) ||
                fixedSites.Any(site => !HasCurrentFixedSite(actor, site)))) return false;
            snapshot = SubmitGoalTask(TaskIdentity(run.Boundary), job.Title, remaining, job.StepAnchors[job.Cursor],
                Guid.NewGuid(), goal.Id, goal.ForbidWormhole, job.Cursor == 0 ? job.ExactFirstItem : null,
                priorAdjacent, offset, priorReceipts, run.ProcessId, run.HistoryEpoch,
                job.RequireWorldSpawn, job.PreferObservedShore, method, source, destination, outputSlots);
            if (snapshot.TaskId == Guid.Empty) return false;
            taskLedger[snapshot.TaskId].FixedSiteReferences = fixedSites;
            CarryGoalFishingProgress(job, snapshot.TaskId);
            goal.PreviousTasks.Add(job.Id);
            goal.TaskId = snapshot.TaskId;
            goal.Progress = FormatTaskPublic(snapshot);
            goal.PlanningProblem = null;
            goal.PlanPending = false;
            return true;
        }

        private bool CanChangeTravel(CompanionTaskStep step) =>
            taskOperations.TryGetValue(step.Operation, out var operation) && operation.SeeksTravel && !IsGoalObservation(step) &&
            (step.Operation != "use_furniture" || StepText(step.Arguments, "action") != "stand") &&
            (step.Operation != "transfer_item" || TaskStepInputs(step).OfType<string>().Any(source =>
                source.StartsWith("chest:", StringComparison.Ordinal) || IsStepReference(source)));

        private string TravelChangeUnavailable(Actor actor, TaskJob job)
        {
            if (OwnsContinuousFishing(actor, job.Id) || actor.Fishing?.OwnerTaskId == job.Id)
                return "队友已经开始这个目标的钓鱼，仍会按原委托继续。";
            if (actor.TaskWork == job && actor.TaskControlId == job.Id && actor.TaskTravel is TaskTravel travel)
            {
                if (travel.Arrived || travel.LocalHold || job.Current?.WorksiteReached == true)
                    return "队友已到达本阶段的作业地点，原作业继续。";
                return null;
            }
            if (job.Current?.WorksiteReached == true || job.Current?.Issued == true)
                return "队友正在现场操作，原作业继续。";
            // A native work phase that is still finding a stand can accept
            // method constraints before it publishes its next TaskTravel.
            return job.Cursor < job.Steps.Count && CanChangeTravel(job.Steps[job.Cursor]) ? null :
                "当前阶段没有待换的交通路段。";
        }

        private void RecallGoalThroughOwner(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var chat = run.Conversation;
            var args = command.Call.Arguments;
            if (!ChatFields(args, "goal_id", "end_old_work") || !ChatString(args, "goal_id", 36, out var id) ||
                !ChatBool(args, "end_old_work", out var end) || id != null && end == true || run.ResumeGoal != null ||
                (id == null ? run.Semantics?.Act != "commission" : run.Semantics?.Act != "revise") ||
                run.Semantics.Effects.Count != (end == true ? 2 : 1) ||
                run.Semantics.Effects[0].Effect != "recall_to_owner" || !run.Semantics.Allows("recall_to_owner", args) ||
                end == true && !run.Semantics.Allows("stop_activity", NoOperationArguments))
            { RejectChatTool(command, ChatAuthority.Denied); return; }

            string dedup = "chat_wormhole:" + (id ?? "") + ":" + (end == true);
            if (run.Consumed.TryGetValue(dedup, out var admitted))
            {
                command.Reply.TrySetResult(new LlmToolResult(command.Call.Id, admitted.Output(), admitted.IsError,
                    recoveryFact: admitted.Label(), repeated: true));
                return;
            }
            var goal = chat.Goal;
            TaskJob job = null;
            if (id != null && (!Guid.TryParse(id, out var target) || goal == null || target != goal.Id ||
                !HasLiveGoal(chat) || goal.ForbidWormhole && run.Semantics.WormholePermission != "allow" ||
                run.Semantics.WormholePermission == "forbid" || goal.PlanningPaused || run.GoalAtSend != goal.Id ||
                run.GoalVersionAtSend != goal.Version || chat.ControlEpoch != run.StartingControlEpoch ||
                !taskLedger.TryGetValue(goal.TaskId, out job) || actor.Generation != job.Identity.Activation))
            { RejectChatTool(command, "目标、虫洞许可或上次原版结算已变化。原有任务继续。"); return; }
            if (job?.GoalWormholePending == true)
            { RejectChatTool(command, "同一目标已有一项虫洞传送未获最终回执。", repeated: true); return; }
            if (job != null && HasUnsettledResource(job))
            { RejectChatTool(command, "当前已提交的原版操作仍在结算，原作业继续。", code: "goal_waiting"); return; }
            var step = new CompanionTaskStep("recall_to_owner", NoOperationArguments);
            var steps = new[] { step };
            if (id == null && run.SubmittedPlans.ContainsKey(PlanFingerprint(steps)))
            {
                SubmitChatTask(command, TaskIdentity(run.Boundary), "召回队友", steps);
                return;
            }
            if (!run.Authority.Plan(steps, out var cost))
            { RejectChatTool(command, cost.Denial); return; }
            if (!QueryManualRecall(actor.Profile.Id, out var failure))
            { RejectChatTool(command, failure); return; }
            if (job == null && end != true && !HasLiveGoal(chat) && actor.Fishing == null)
            {
                // A free-body one-off remains an ordinary native task.
                // The existing Task attempt owns late water/movement echoes.
                SubmitChatTask(command, TaskIdentity(run.Boundary), "召回队友", steps);
                return;
            }
            var card = NewChatAction(command, job == null ? "召回队友" : "当前目标经虫洞到玩家处", dedup, markAccepted: false);
            if (card == null) return;
            card.TaskId = job?.Id.ToString("N");
            if (job != null) job.GoalWormholePending = true;
            bool issued = TryRecall(actor.Profile.Id, automatic: false, chatResult: (state, message, pendingLateResult) =>
            {
                bool stillAwaiting = state == "running" || pendingLateResult;
                if (job != null) job.GoalWormholePending = stillAwaiting;
                // Single-player confirmation can run inside TryRecall.
                // Publish actual admission before the awaiting provider round
                // can mistake this synchronous receipt for an unhandled order.
                if (state == "succeeded" || state == "running" || state == "unconfirmed")
                    MarkChatEffectAccepted(run);
                if (state == "succeeded" && end == true && chat.ControlEpoch == run.StartingControlEpoch &&
                    chat.Goal == goal && ChatIdentityCurrent(run))
                {
                    RetireTaskForActor(actor, "按本次召回要求结束旧工作。");
                    EndFishingActivity(actor);
                }
                if (!card.Settled) CompleteChatAction(command, card, state, message, stillAwaiting);
                else
                {
                    if (card.AwaitingNativeSettlement && !stillAwaiting) --chat.PendingActions;
                    card.AwaitingNativeSettlement = stillAwaiting;
                    UpdateChatAction(run, card, state, message, recover: true);
                }
            });
            if (!issued)
            {
                if (job != null) job.GoalWormholePending = false;
                run.Consumed.Remove(dedup);
                if (!card.Settled) CompleteChatAction(command, card, "failed", "未能提交传送。");
                return;
            }
            MarkChatEffectAccepted(run);
            run.Authority.Commit(cost);
            if (job != null && chat.Goal == goal)
            {
                if (run.Semantics.WormholePermission == "allow") goal.ForbidWormhole = job.ForbidWormhole = false;
                ++goal.Version;
                ++chat.ControlEpoch;
                goal.PlanOrigins.Add((run.Id, run.PlayerText));
            }
        }
    }
}
