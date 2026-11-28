using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using JueMingR.Features.MapMarkers;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Llm;
using JueMingR.TerrariaHost.ItemBrowser;
using JueMingR.TerrariaHost.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private enum GoalIntent { Chat, Status, Locate, Commission, Investigate, Revise, Return }

        private sealed class ChatSiteProposal
        {
            internal ChatGoal Goal;
            internal Guid OfferedIn;
            internal long ObservedAt, MemoryEpoch;
        }

        // A goal is game-thread state within one owner, companion and world.
        // Only the run that grounds it can admit work. Later runs can read it,
        // or replace the scoped selectors with fresh player evidence.
        private sealed class ChatGoal
        {
            internal ChatBoundary Boundary;
            internal FishingAnchor Anchor;
            internal string Subject, RawEvidence, Action, Finish, Biome, Liquid, RelativeTo, Reference, SearchPurpose, Coast;
            internal int Radius, Quantity;
            internal int Ore = -1;
            internal string PriorPlace;
            internal Point? PriorPoint;
            internal Guid TaskId;
            internal Guid RevisionTaskId;
            internal bool Cancelled;
            internal CompanionTaskOutcome SiteObservation;
            internal string Progress;
            internal string Purpose => SearchPurpose ?? (Action == "fish" ? "fish" : Action == "observe" || Action == "survey" ? "observe" : "stand");
            internal string End => Finish == "stay" && Action != "fish" ? Finish : Action;
        }

        private static readonly LlmToolDefinition[] GoalChatTools =
        {
            ChatTool("interpret_goal", "理解本条消息。locate 仅查位置，commission 接普通委托，investigate 接玩家刚委托的上一项现场调查，revise 改当前委托，status 查同一件事，return 按明确指令返回。" +
                "subject 是原话中的目标，evidence 是完整委托片段，action_evidence 是其中表示行动的独立片段。" +
                "前往、停留、钓鱼各自引用对应原话。finish=stay 引用实际收尾。玩家写明搜索距离时 radius 用原话的图格数。只查询选 locate；矿物用 material，没指定矿种时用 ore。接续调查传本条原话和行动证据；要求到场后等候时加 finish=stay 和 finish_evidence，明确指定最近时加 selection=nearest。",
                "\"intent\":{\"type\":\"string\",\"enum\":[\"chat\",\"status\",\"locate\",\"commission\",\"investigate\",\"revise\",\"return\"]},\"subject\":{\"type\":\"string\"}," +
                "\"action\":{\"type\":\"string\",\"enum\":[\"arrive\",\"stay\",\"fish\",\"observe\"]},\"finish\":{\"type\":\"string\",\"enum\":[\"stay\"]}," +
                "\"evidence\":{\"type\":\"string\"},\"action_evidence\":{\"type\":\"string\"},\"finish_evidence\":{\"type\":\"string\"}," +
                "\"biome\":{\"type\":\"string\"},\"liquid\":{\"type\":\"string\",\"enum\":[\"water\",\"shimmer\",\"honey\",\"lava\"]}," +
                "\"material\":{\"type\":\"string\"},\"selection\":{\"type\":\"string\",\"enum\":[\"nearest\"]}," +
                "\"relative_to\":{\"type\":\"string\",\"enum\":[\"companion\",\"here\",\"selected\",\"reference\"]},\"reference\":{\"type\":\"string\"}," +
                "\"reference_evidence\":{\"type\":\"string\"},\"purpose\":{\"type\":\"string\",\"enum\":[\"fish\",\"stand\",\"observe\"]}," +
                "\"radius\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":8400}," +
                "\"quantity\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}", ",\"required\":[\"intent\"]"),
            ChatTool("find_game", "查询现场与知识。sites 按已登记目标找地点；capabilities 给简要概览；details 按 operation 查能力参数；" +
                "observe 按 operation 做登记的现场观察；tool 用 operation 指定其他只读工具，arguments 传它的参数。",
                "\"kind\":{\"type\":\"string\",\"enum\":[\"sites\",\"capabilities\",\"details\",\"observe\",\"tool\"]}," +
                OperationField + ",\"arguments\":{\"type\":\"object\"}", ",\"required\":[\"kind\"]"),
            ChatTool("start_local_task", "有本轮明确委托时，交给游戏调查、行走和完成普通目标。site 可用当前查到的地点凭据，未查实可留空。" +
                "其他能力用 operation 指定登记的动作工具，arguments 传它的参数。",
                "\"site\":{\"type\":\"string\"}," + OperationField + ",\"arguments\":{\"type\":\"object\"}")
        };

        private bool DispatchGoalChatTool(ChatCommand command, Actor actor)
        {
            switch (command.Call.Name)
            {
                case "interpret_goal": InterpretChatGoal(command, actor); return true;
                case "find_game": FindChatGame(command, actor); return true;
                case "start_local_task": StartChatGoal(command, actor); return true;
                default: return false;
            }
        }

        private void InterpretChatGoal(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var args = command.Call.Arguments;
            if (!ChatString(args, "intent", 12, out string label) || String.IsNullOrWhiteSpace(label) ||
                !Enum.TryParse(label, true, out GoalIntent intent) || !String.Equals(intent.ToString(), label, StringComparison.OrdinalIgnoreCase))
            { RejectChatTool(command, "请选择要查的位置、委托或当前进度。"); return; }
            if (run.Intent.HasValue || run.SubmittedPlans.Count != 0)
            { RejectChatTool(command, "本条消息已经登记目标。", repeated: true); return; }
            if (run.OnsiteRequested && intent != (run.Authority.RequestsSurvey ? GoalIntent.Investigate : GoalIntent.Commission))
            { RejectChatTool(command, "请按本条原话登记现场调查或钓鱼，查询另用游戏资料入口。"); return; }
            if (intent == GoalIntent.Chat || intent == GoalIntent.Status)
            {
                if (!ChatFields(args, "intent")) { RejectChatTool(command, "普通聊天与追问无需登记新目标。"); return; }
                run.Intent = intent;
                var prior = CurrentChatGoal(run);
                string summary = intent == GoalIntent.Chat ? "直接回复玩家。" : prior != null ? ExplainChatGoal(run, prior) :
                    run.Proposal?.Goal.Progress ?? FormatTaskPublic(GetTask(run.Boundary.Owner, run.Boundary.Profile));
                ReplyToGoal(command, summary, official: intent == GoalIntent.Status);
                return;
            }
            if (intent == GoalIntent.Investigate) { InterpretSurvey(command, actor); return; }
            if (intent == GoalIntent.Return) { InterpretSurveyReturn(command, actor); return; }

            if (!ChatFields(args, "intent", "subject", "action", "finish", "evidence", "action_evidence", "finish_evidence",
                    "biome", "liquid", "material", "relative_to", "reference", "reference_evidence", "purpose", "radius", "quantity") ||
                !ChatString(args, "subject", 96, out string subject) || !ChatString(args, "action", 8, out string action) ||
                !ChatString(args, "finish", 8, out string finish) || finish != null && finish != "stay" ||
                !ChatString(args, "evidence", 400, out string evidence) ||
                !ChatString(args, "action_evidence", 80, out string cue) || !ChatString(args, "finish_evidence", 80, out string endCue) ||
                !ChatString(args, "biome", 32, out string biome) || !ChatString(args, "liquid", 12, out string liquid) ||
                !ChatString(args, "material", 64, out string material) ||
                !ChatString(args, "relative_to", 12, out string relative) || !ChatString(args, "reference", 96, out string reference) ||
                !ChatString(args, "reference_evidence", 80, out string referenceCue) || !ChatString(args, "purpose", 8, out string purpose) ||
                !ReadChatInt(args, "radius", 0, 0, 8400, out int radius) || !ReadChatInt(args, "quantity", 0, 0, 100, out int quantity))
            { RejectChatTool(command, "地点目标缺少可用条件。"); return; }

            bool revised = intent == GoalIntent.Revise;
            var previous = revised ? CurrentChatGoal(run) : null;
            Guid revisionTask = previous == null ? Guid.Empty : previous.TaskId == Guid.Empty ? previous.RevisionTaskId : previous.TaskId;
            string namedOrigin = ExplicitSiteOrigin(run.Authority.GameRequestText);
            int? requestedRadius = run.Authority.LocalSearchRadius;
            if (requestedRadius.HasValue && (requestedRadius <= 0 || requestedRadius > 8400 || radius != requestedRadius))
            {
                string reason = requestedRadius > 0 && requestedRadius <= 8400 ?
                    "本条消息把搜索范围限定在 " + requestedRadius + " 格内，请按这个距离核实地点。" :
                    "本条消息给出的搜索距离无法用于查找地点。";
                RejectChatTool(command, reason);
                return;
            }
            if (revised && (previous == null || previous.Cancelled || previous.Action == "observe" || !RevisionTaskCurrent(actor, revisionTask)))
            { RejectChatTool(command, "原委托已停止或结束，需要一条新的明确委托。"); return; }
            if (revised && (subject != null && subject != previous.Subject || biome != null && NormalizeSiteBiome(biome) != previous.Biome ||
                liquid != null && liquid != previous.Liquid || action != null && action != previous.Action ||
                previous.TaskId != Guid.Empty && previous.Quantity > 0 || args.ContainsKey("quantity") && quantity != previous.Quantity ||
                args.ContainsKey("radius") && radius != previous.Radius && !requestedRadius.HasValue ||
                // A revision carries previous scope forward only after the new
                // words identify at least one actual change to that scope.
                !(relative != null && (relative == namedOrigin || relative == "reference" && reference != null) ||
                    requestedRadius.HasValue && radius != previous.Radius ||
                    finish == "stay" && previous.Finish != "stay" && previous.Action != "stay" && ChatAuthority.NamesWaiting(endCue))))
            { RejectChatTool(command, "这条修订需要指向当前委托，并写清要调整的距离、参照点或到达后的安排。"); return; }

            subject = previous?.Subject ?? subject;
            if (intent == GoalIntent.Locate && action == "fish" && purpose == null) purpose = "fish";
            action = previous?.Action ?? (intent == GoalIntent.Locate ? "observe" : action);
            quantity = previous?.Quantity ?? quantity;
            if (run.OnsiteRequested && (action != "fish" || run.Authority.RequestsCoastalQuestFishing))
            {
                RejectChatTool(command, run.Authority.RequestsCoastalQuestFishing ? (run.Authority.QuestFishingQuantity == 1 ?
                    "请用已登记的渔夫任务鱼操作。" : CoastalQuestQuantityLimit) : "本条委托要求到场钓鱼。");
                return;
            }
            string groundedOcean = null;
            if (String.IsNullOrWhiteSpace(subject) || !revised && !run.Authority.ContainsRaw(subject) ||
                action != "arrive" && action != "stay" && action != "fish" && action != "observe" && action != "survey" ||
                finish == "stay" && (action == "fish" && quantity == 0 || action == "observe") ||
                action != "fish" && quantity != 0 || action == "fish" && !revised && !run.Authority.FishingQuantity(quantity) ||
                purpose != null && (intent != GoalIntent.Locate || purpose != "fish" && purpose != "stand" && purpose != "observe") ||
                intent != GoalIntent.Locate && (action == "observe" ||
                    !run.Authority.GroundLocalGoal(evidence, subject, cue, action, finish != null ? endCue ?? "" : null, revised, out groundedOcean) ||
                    run.Authority.WorldSite != null))
            { RejectChatTool(command, ChatAuthority.Denied); return; }

            biome = previous?.Biome ?? NormalizeSiteBiome(biome);
            liquid = previous?.Liquid ?? liquid;
            string coast = previous?.Coast ?? groundedOcean;
            if (coast != null && (radius > 0 || biome != null && biome != "ocean" || liquid != null && liquid != "water"))
            { RejectChatTool(command, "该海岸的钓鱼路线无法同时满足这组范围或水域条件，队友还没出发。"); return; }
            if (coast != null) biome = "ocean";
            int ore = previous?.Ore ?? -1;
            bool namedPlace = biome == null && liquid == null && ExactChatDestinations(subject, run.Anchor).Any();
            if (material != null && (revised || intent != GoalIntent.Locate || liquid != null || purpose == "fish" ||
                !TryChatSearchOre(material, out ore) || !TryChatSearchOre(subject, out int actualOre) || actualOre != ore))
            { RejectChatTool(command, "不能从本条消息确定要找哪种原版矿物。"); return; }
            if (material == null && intent == GoalIntent.Locate && liquid == null && purpose != "fish" && !namedPlace &&
                TryChatSearchOre(subject, out int inferredOre)) ore = inferredOre;
            if (biome == "shimmer" && liquid == null && action != "fish" && purpose != "fish")
            {
                biome = null;
                liquid = "shimmer";
            }
            if (liquid != null && liquid != "water" && liquid != "honey" && liquid != "lava" && liquid != "shimmer" ||
                action == "fish" && liquid == "shimmer" || biome == "unknown" ||
                !namedPlace && !MatchesExplicitSite(subject, biome, liquid, action == "fish" || purpose == "fish"))
            { RejectChatTool(command, "当前目标的液体条件与活动不符。"); return; }
            relative = relative ?? previous?.RelativeTo ?? "companion";
            if (relative != "companion" && relative != "here" && relative != "selected" && relative != "reference")
            { RejectChatTool(command, "没有可用的距离参照。"); return; }
            if (namedOrigin != null && namedOrigin != relative)
            { RejectChatTool(command, "距离参照与本条消息里的位置不一致。"); return; }
            if (relative == "reference" && String.IsNullOrWhiteSpace(reference ?? previous?.Reference) ||
                relative != "reference" && reference != null || reference != null &&
                (!run.Authority.ContainsRaw(referenceCue) || !ExactChatDestination(reference, referenceCue)))
            { RejectChatTool(command, "地点参照与指定方式不符。"); return; }
            var goal = new ChatGoal
            {
                Boundary = run.Boundary, Anchor = revised && !args.ContainsKey("relative_to") ? previous.Anchor : run.Anchor,
                Subject = subject, RawEvidence = evidence, Action = action, Finish = finish ?? previous?.Finish,
                Biome = biome, Liquid = liquid, Ore = ore, RelativeTo = relative, Coast = coast,
                Reference = relative == "reference" ? reference ?? previous?.Reference : null,
                SearchPurpose = purpose,
                Radius = revised && !args.ContainsKey("radius") ? previous.Radius : radius,
                Quantity = quantity,
                RevisionTaskId = revisionTask,
                PriorPlace = previous?.PriorPlace ?? run.Authority.PriorShimmer,
                PriorPoint = previous?.PriorPoint ?? run.Authority.PriorShimmerPoint,
                Progress = "已记下要找「" + subject + "」，还没有核实地点。"
            };
            if (run.Authority.ReferencesLastShimmer && !goal.PriorPoint.HasValue)
            { RejectChatTool(command, "发话时没有可确认的上一次微光池记录。"); return; }
            run.Intent = intent;
            run.Goal = goal;
            if (intent != GoalIntent.Locate) run.Conversation.PendingGoal = goal;
            if (intent == GoalIntent.Commission && goal.Action == "fish")
            {
                run.OnsiteRejection = null;
                Volatile.Write(ref run.OnsiteReady, 1);
            }
            ReplyToGoal(command, goal.Progress, official: true);
        }

        private void FindChatGame(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var args = command.Call.Arguments;
            if (!ChatFields(args, "kind", "operation", "arguments") || !ChatString(args, "kind", 16, out string kind) ||
                !ChatString(args, "operation", 64, out string operation) || !ReadTaskArguments(args, out var arguments))
            { RejectChatTool(command, "请指定要查询的资料。"); return; }

            switch (kind)
            {
                case "sites" when operation == null && arguments.Count == 0:
                    var goal = run.Goal;
                    if (goal == null) { RejectChatTool(command, "先说明要找的地方及限制条件。"); return; }
                    var found = QueryChatGoalSite(run, goal, actor);
                    string evidence = found.Detail + (found.Value == null ? "" : "\n地点凭据：" + found.Value);
                    bool queryError = found.State == "rejected" || found.State == "failed";
                    if (SiteEvidenceUnchanged(goal.SiteObservation, found))
                    {
                        command.Reply.TrySetResult(new LlmToolResult(command.Call.Id, evidence, queryError,
                            recoveryFact: ShortChatFact(goal.Progress), repeated: true));
                        return;
                    }
                    goal.SiteObservation = found;
                    goal.Progress = SiteChatProgress(goal, found);
                    if (run.Intent == GoalIntent.Locate && !queryError &&
                        (goal.Liquid != null || goal.Biome != null || goal.Ore >= 0 || found.Completed == 1 && found.Value != null))
                        RememberChatProposal(run, goal);
                    CompleteChatQuery(command, evidence, goal.Progress, error: queryError, evidenceChanged: true);
                    Volatile.Write(ref run.OfficialProgress, ExplainChatGoal(run, goal));
                    return;
                case "capabilities" when operation == null && arguments.Count == 0:
                    string overview = ChatCapabilityOverview();
                    Volatile.Write(ref run.OfficialProgress, overview.Split('\n')[0]);
                    CompleteCapabilityQuery(command, "overview", overview, null);
                    return;
                case "details" when operation != null && arguments.Count == 0:
                    var detail = GoalRegisteredChatTools().FirstOrDefault(tool => tool.Name == operation);
                    if (detail != null)
                        CompleteCapabilityQuery(command, "chat-detail:" + operation, detail.Description + "\n参数：" + detail.SchemaJson, null);
                    else if (!DispatchChatTaskTool(ForwardChatTool(command, "describe_capability", new Dictionary<string, object> { ["operation"] = operation })))
                        RejectChatTool(command, "没有找到相关能力。");
                    return;
                case "observe" when operation != null:
                    DispatchChatTaskTool(ForwardChatTool(command, "observe_game", new Dictionary<string, object>
                    {
                        ["operation"] = operation, ["arguments"] = arguments
                    }));
                    return;
                case "tool" when operation != null && IsReadChatTool(operation):
                    if (operation != "query_world_materials" || !arguments.TryGetValue("report", out var report) || Equals(report, false))
                    { DispatchChatTool(ForwardChatTool(command, operation, arguments)); return; }
                    break;
            }
            RejectChatTool(command, "这项查询或其参数不可用。");
        }

        private void StartChatGoal(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var args = command.Call.Arguments;
            if (!ChatFields(args, "site", "operation", "arguments") || !ChatString(args, "site", 64, out string site) ||
                !ChatString(args, "operation", 64, out string operation) || !ReadTaskArguments(args, out var arguments))
            { RejectChatTool(command, "任务参数不完整。"); return; }

            if (operation != null)
            {
                if (run.OnsiteRequested && site == null && IsRegisteredTaskSubmission(operation) && RepeatOnsiteTaskReceipt(command)) return;
                if (site != null || run.Intent.HasValue || IsReadChatTool(operation) && operation != "query_world_materials" ||
                    !GoalRegisteredChatTools().Any(tool => tool.Name == operation) ||
                    (operation == "write_world_memory" || operation == "query_world_materials") && !run.Authority.WriteMemory)
                { RejectChatTool(command, ChatAuthority.Denied); return; }
                DispatchChatTool(ForwardChatTool(command, operation, arguments));
                return;
            }

            var goal = run.Goal;
            if (run.OnsiteRequested && goal == null && RepeatOnsiteTaskReceipt(command)) return;
            if (arguments.Count != 0 || !run.Anchor.Valid || goal == null || goal.Cancelled ||
                String.IsNullOrWhiteSpace(goal.RawEvidence) || run.Intent != GoalIntent.Commission && run.Intent != GoalIntent.Revise &&
                    run.Intent != GoalIntent.Investigate && run.Intent != GoalIntent.Return)
            { RejectChatTool(command, ChatAuthority.Denied); return; }
            if (goal.TaskId != Guid.Empty)
            { ReplyToGoal(command, ExplainChatGoal(run, goal), official: true, repeated: true); return; }
            if (Volatile.Read(ref run.OnsiteReady) != 0)
            {
                if (Volatile.Read(ref run.OnsiteAttempted) != 0)
                { RejectChatTool(command, ExplainChatGoal(run, goal), repeated: true); return; }
                Volatile.Write(ref run.OnsiteAttempted, 1);
            }
            if (!(goal.Action == "return" ? ReturnTaskCurrent(actor, goal.RevisionTaskId) : RevisionTaskCurrent(actor, goal.RevisionTaskId)))
            { BlockChatGoal(command, goal, "原任务已经结束，这次调整没有开始。"); return; }
            if (run.Intent == GoalIntent.Investigate)
            {
                if (!ChatProposalCurrent(run.Proposal, run.Boundary) || run.Conversation.ControlEpoch != run.StartingControlEpoch)
                { BlockChatGoal(command, goal, "刚才的调查线索已经失效，队友还没出发。"); return; }
            }

            if (site != null && site != goal.SiteObservation?.Value && (run.Intent != GoalIntent.Investigate || site != run.Proposal?.Goal.SiteObservation?.Value))
            { BlockChatGoal(command, goal, "这处地点缺少当前委托的现场凭据，队友还没出发。"); return; }
            site = site ?? goal.SiteObservation?.Value;
            // The model supplies intent, never the native plan or an arbitrary
            // reference. The host builds only ordinary, bounded actions here.
            IReadOnlyList<CompanionTaskStep> steps;
            var taskAnchor = goal.Anchor;
            if (goal.Action == "return")
            {
                steps = new[] { new CompanionTaskStep("move_to", new Dictionary<string, object> { ["destination"] = "owner" }) };
            }
            else if (goal.Coast != null)
            {
                var fishing = new CompanionTaskStep("fish_at", new Dictionary<string, object>
                {
                    ["destination"] = goal.Coast, ["quantity"] = goal.Quantity
                });
                steps = goal.Finish == "stay" ? new[] { fishing, new CompanionTaskStep("stand_by", NoOperationArguments) } : new[] { fishing };
            }
            else if (goal.PriorPlace != null && goal.Action != "survey")
            {
                if (!CurrentPriorChatPlace(goal, out _))
                { BlockChatGoal(command, goal, "发话时记录的微光池已无法确认，队友还没出发。"); return; }
                if (!WithinChatSiteRange(actor, goal, goal.PriorPlace))
                { BlockChatGoal(command, goal, ChatSiteRangeMiss(goal)); return; }
                if (goal.End != "arrive" && goal.End != "stay")
                { BlockChatGoal(command, goal, "这处记录目前只能用于前往或留守。"); return; }
                taskAnchor = new FishingAnchor(goal.Anchor, goal.PriorPlace, goal.PriorPoint.Value);
                var move = new CompanionTaskStep("move_to", new Dictionary<string, object>
                { ["destination"] = "memory", ["reference"] = goal.PriorPlace });
                steps = goal.End == "stay" ? new[] { move, new CompanionTaskStep("stand_by", NoOperationArguments) } : new[] { move };
            }
            else if (goal.Biome == null && goal.Liquid == null && goal.Ore < 0)
            {
                var found = site == null ? QueryChatGoalSite(run, goal, actor) : null;
                site = site ?? found?.Value;
                if (site == null || !ExactChatDestination(site, goal.Subject) || goal.End == "observe")
                { BlockChatGoal(command, goal, goal.Radius > 0 ? found?.Detail ?? ChatSiteRangeMiss(goal) : "还缺少能查实这处地点的条件，队友还没出发。"); return; }
                if (goal.Radius > 0)
                {
                    if (!TryChatSiteWithinRange(actor, goal, site, out var point))
                    { BlockChatGoal(command, goal, ChatSiteRangeMiss(goal)); return; }
                    // The next native update revalidates this exact point.
                    // Editing a marker between admission and travel cannot widen the area.
                    taskAnchor = new FishingAnchor(goal.Anchor, site, point);
                }
                var destination = new Dictionary<string, object> { ["destination"] = "reference", ["reference"] = site };
                if (goal.Quantity != 0) destination["quantity"] = goal.Quantity;
                var move = new CompanionTaskStep(goal.End == "fish" ? "fish_at" : "move_to", destination);
                steps = goal.End == "stay" || goal.Finish == "stay" ?
                    new[] { move, new CompanionTaskStep("stand_by", NoOperationArguments) } : new[] { move };
            }
            else
            {
                if (site != null && !TryChatSite(site, actor, goal.Anchor, goal.Biome, goal.Liquid, goal.Purpose, goal.RelativeTo, goal.Reference, goal.Radius, goal.Ore))
                {
                    if (goal.Action != "survey") { BlockChatGoal(command, goal, "地点的现场情况已变化，队友还没出发。"); return; }
                    site = null; // The scoped survey may re-observe after a clue expires.
                }
                var selectors = ChatSiteSelectors(goal);
                selectors["finish"] = goal.Action == "survey" ? "survey" : goal.End;
                if (site != null) selectors["site"] = site;
                if (goal.Quantity > 0) selectors["quantity"] = goal.Quantity;
                var investigate = new CompanionTaskStep("investigate_site", selectors);
                steps = (goal.Action == "fish" || goal.Action == "survey") && goal.Finish == "stay" ?
                    new[] { investigate, new CompanionTaskStep("stand_by", NoOperationArguments) } : new[] { investigate };
            }
            string title = goal.Action == "return" ? "返回玩家身边" : goal.Action == "survey" ? "现场调查「" + goal.Subject + "」" + (goal.Finish == "stay" ? "并原地等候" : "") :
                goal.End == "fish" ? "去「" + goal.Subject + "」钓鱼" : goal.End == "stay" ? "去「" + goal.Subject + "」等你" :
                goal.End == "observe" ? "调查「" + goal.Subject + "」" : "前往「" + goal.Subject + "」";
            var result = SubmitTask(TaskIdentity(run.Boundary), title, steps, taskAnchor, Guid.ParseExact(OperationId(command), "N"));
            if (result.TaskId != Guid.Empty)
            {
                goal.TaskId = result.TaskId;
                run.Conversation.Goal = goal;
                run.Conversation.PendingGoal = null;
                run.Conversation.Proposal = null;
                run.Conversation.ControlEpoch++;
            }
            goal.Progress = FormatTaskPublic(result);
            Volatile.Write(ref run.OfficialProgress, goal.Progress);
            string receipt = FormatTask(result);
            CompleteChatQuery(command, receipt, goal.Progress, error: result.State == "rejected", privateFact: receipt);
        }

        private static bool TryChatOre(string name, out int type)
        {
            type = -1;
            if (String.IsNullOrWhiteSpace(name)) return false;
            var matches = ContentSamples.ItemsByType.Values.Where(item => item.createTile >= 0 && item.createTile < TileID.Count &&
                TileID.Sets.Ore[item.createTile] && NativeKnowledgeQuery.NameMatches(item, name.Trim())).Select(item => item.createTile).Distinct().Take(2).ToArray();
            if (matches.Length != 1) return false;
            type = matches[0];
            return true;
        }

        private static bool TryChatSearchOre(string name, out int type)
        {
            if (TryChatOre(name, out type)) return true;
            if (NamesSite(name, "ore") || NamesSite(name, "ores") || NamesSite(name, "矿"))
            { type = AnySiteOre; return true; }
            return false;
        }

        private void RememberChatProposal(ChatRun run, ChatGoal goal)
        {
            run.Conversation.Proposal = new ChatSiteProposal
            {
                Goal = goal, OfferedIn = run.Id, ObservedAt = System.Diagnostics.Stopwatch.GetTimestamp(),
                MemoryEpoch = SharedWorldMemory?.Epoch ?? 0
            };
        }

        private bool ChatProposalCurrent(ChatSiteProposal proposal, ChatBoundary boundary) => proposal != null &&
            proposal.Goal.Boundary.Equals(boundary) && proposal.MemoryEpoch == (SharedWorldMemory?.Epoch ?? 0) &&
            System.Diagnostics.Stopwatch.GetTimestamp() - proposal.ObservedAt <= 120L * System.Diagnostics.Stopwatch.Frequency;

        private static string SurveyNotDeparted(ChatGoal prior) => prior.SiteObservation.Completed > 0 ?
            "查到了「" + prior.Subject + "」的线索，现场调查还没出发。" :
            "还没有查实「" + prior.Subject + "」的位置，队友这次还没出发。";

        private void InterpretSurvey(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var args = command.Call.Arguments;
            var proposal = run.Proposal;
            if (!ChatFields(args, "intent", "evidence", "action_evidence", "selection", "finish", "finish_evidence") ||
                !ChatString(args, "evidence", 400, out string evidence) || !ChatString(args, "action_evidence", 80, out string cue) ||
                !ChatString(args, "selection", 8, out string selection) || selection != null && selection != "nearest" ||
                !ChatString(args, "finish", 8, out string finish) || !ChatString(args, "finish_evidence", 80, out string finishCue) ||
                !run.Authority.GroundsSurvey(evidence, cue, finish, finishCue, out bool stays))
            { RejectChatTool(command, ChatAuthority.Denied); return; }
            if (!ChatProposalCurrent(proposal, run.Boundary))
            { RejectChatTool(command, "刚才的地点线索已经无法确认，请说一下要去查什么。队友还没出发。"); return; }
            if (selection == "nearest" && !run.Authority.RequestsNearestSurvey)
            { RejectChatTool(command, "这条消息没有指定最近的一处。请确认要调查的位置。"); return; }
            if (selection == null && run.Authority.RequestsNearestSurvey)
            { RejectChatTool(command, "请按玩家说的‘最近’选地点。队友还没出发。"); return; }
            if (selection == null && run.Authority.PointsAtSurveyCandidate && proposal.Goal.SiteObservation.Completed != 1)
            {
                Volatile.Write(ref run.OnsiteNeedsChoice, 1);
                run.Conversation.Proposal = new ChatSiteProposal { Goal = proposal.Goal, OfferedIn = run.Id,
                    ObservedAt = proposal.ObservedAt, MemoryEpoch = proposal.MemoryEpoch };
                RejectChatTool(command, "刚才有不止一处可能的线索，你是指哪一处？队友还没出发。");
                return;
            }
            var prior = proposal.Goal;
            var goal = new ChatGoal
            {
                Boundary = run.Boundary, Anchor = prior.Anchor, Subject = prior.Subject, RawEvidence = evidence,
                Action = "survey", Finish = stays ? "stay" : null, Biome = prior.Biome, Liquid = prior.Liquid, Ore = prior.Ore,
                RelativeTo = prior.RelativeTo, Reference = prior.Reference, Radius = prior.Radius,
                SearchPurpose = prior.SearchPurpose, SiteObservation = prior.SiteObservation,
                Progress = SurveyNotDeparted(prior)
            };
            if (prior.Liquid == null && prior.Ore < 0 && prior.SiteObservation.Completed == 1 &&
                prior.SiteObservation.Value is string named && ExactChatDestination(named, prior.Subject))
            {
                WorldMemory.Place saved = null;
                SharedWorldMemory?.TryGetPlace(named, out saved);
                string liquid = saved?.Category == "shimmer" || NamesSite(prior.Subject, "微光") || NamesSite(prior.Subject, "shimmer") ? "shimmer" :
                    NamesSite(prior.Subject, "蜂蜜") || NamesSite(prior.Subject, "honey") ? "honey" :
                    NamesSite(prior.Subject, "岩浆") || NamesSite(prior.Subject, "熔岩") || NamesSite(prior.Subject, "lava") ? "lava" :
                    NamesSite(prior.Subject, "水池") || NamesSite(prior.Subject, "水面") || NamesSite(prior.Subject, "water") ? "water" : null;
                int ore = saved?.Category == "ore" ? saved.OreTileType : TryChatSearchOre(prior.Subject, out int namedOre) ? namedOre : -1;
                if (liquid != null || ore >= 0)
                {
                    // A recognized name supplies a fixed clue. Its title and
                    // saved category say what to inspect, not what is still there.
                    int reach = 12;
                    if (!TrySiteCenterReference(actor, prior.Anchor, named, out var namedPoint))
                    { RejectChatTool(command, "刚才查到的地标已无法确认。队友还没出发。"); return; }
                    if (prior.Radius > 0)
                    {
                        if (!TrySiteSpec(actor, prior.Anchor, prior.Biome, null, prior.Purpose, prior.RelativeTo, prior.Reference,
                                prior.Radius, out var spec))
                        { RejectChatTool(command, ChatSiteRangeMiss(prior)); return; }
                        reach = Math.Min(reach, prior.Radius - (int)Math.Ceiling(Math.Sqrt(SiteDistance(spec.Center, namedPoint))));
                        if (reach <= 0) { RejectChatTool(command, "这个地点在范围边缘，请明确允许现场查看它的周边。队友还没出发。"); return; }
                    }
                    goal.Liquid = liquid;
                    goal.Ore = liquid != null ? -1 : ore;
                    goal.RelativeTo = "reference";
                    goal.Reference = named;
                    goal.Anchor = new FishingAnchor(prior.Anchor, named, namedPoint);
                    goal.Radius = reach;
                    goal.SiteObservation = null;
                }
            }
            run.Intent = GoalIntent.Investigate;
            run.Goal = run.Conversation.PendingGoal = goal;
            run.OnsiteRejection = null;
            Volatile.Write(ref run.OnsiteReady, 1);
            ReplyToGoal(command, goal.Progress, official: true);
        }

        private void InterpretSurveyReturn(ChatCommand command, Actor actor)
        {
            var run = command.Run;
            var prior = CurrentChatGoal(run);
            if (!ChatFields(command.Call.Arguments, "intent") || !run.Authority.RequestsReturn || prior?.TaskId == null ||
                prior.TaskId == Guid.Empty || !ReturnTaskCurrent(actor, prior.TaskId))
            { RejectChatTool(command, "没有可按这条指示返回的在途任务。"); return; }
            var goal = new ChatGoal
            {
                Boundary = run.Boundary, Anchor = run.Anchor, Subject = prior.Subject, RawEvidence = run.Authority.GameRequestText,
                Action = "return", RevisionTaskId = prior.TaskId, Progress = "仍在原任务中，返回尚未受理。"
            };
            run.Intent = GoalIntent.Return;
            run.Goal = run.Conversation.PendingGoal = goal;
            ReplyToGoal(command, goal.Progress, official: true);
        }

        private void BlockChatGoal(ChatCommand command, ChatGoal goal, string reason)
        {
            goal.Progress = reason;
            Volatile.Write(ref command.Run.OfficialProgress, reason);
            CompleteChatQuery(command, reason, reason, error: true);
        }

        private bool ExactChatDestination(string reference, string name)
        {
            if (reference.StartsWith("memory:", StringComparison.Ordinal))
                return TryTaskMemoryDestination(reference, out _, out var saved, out _) && String.Equals(saved, name, StringComparison.OrdinalIgnoreCase);
            if (reference.StartsWith("marker:", StringComparison.Ordinal))
                return TaskMarkers()?.Any(marker => "marker:" + marker.Id == reference &&
                    String.Equals(marker.Name, name, StringComparison.OrdinalIgnoreCase)) == true;
            if (reference.StartsWith("pylon:", StringComparison.Ordinal) && Main.PylonSystem?.Pylons != null)
                return Main.PylonSystem.Pylons.Any(pylon => PylonTaskReference(pylon) == reference &&
                    NamesChatPylon(pylon, name));
            return false;
        }

        private IEnumerable<string> ExactChatDestinations(string subject, FishingAnchor anchor)
        {
            if (TaskMarkers() is IReadOnlyList<MarkerRecord> markers)
                foreach (var marker in markers)
                    if (String.Equals(marker.Name, subject, StringComparison.OrdinalIgnoreCase)) yield return "marker:" + marker.Id;
            if (Main.PylonSystem?.Pylons != null)
                foreach (var pylon in Main.PylonSystem.Pylons)
                    if (NamesChatPylon(pylon, subject)) yield return PylonTaskReference(pylon);
            foreach (var saved in FindTaskMemoryDestinations(subject, anchor.Feet.ToTileCoordinates()))
                if (String.Equals(saved.Name, subject, StringComparison.OrdinalIgnoreCase)) yield return saved.Ref;
        }

        private static bool NamesChatPylon(TeleportPylonInfo pylon, string name)
        {
            string local = SiteBiomeName(NormalizeSiteBiome(pylon.TypeOfPylon.ToString()));
            return String.Equals(PylonTaskName(pylon), name, StringComparison.OrdinalIgnoreCase) ||
                local.Length != 0 && (name == local + "晶塔" || name == local + " 晶塔");
        }

        private bool CurrentPriorChatPlace(ChatGoal goal, out string name)
        {
            name = null;
            return goal.PriorPoint.HasValue && TryTaskMemoryDestination(goal.PriorPlace, out var point, out name, out _) &&
                point == goal.PriorPoint.Value;
        }

        // Canonical names corroborate familiar labels when the player used
        // one. Descriptive wording outside the game glossary remains semantic.
        private static bool MatchesExplicitSite(string subject, string biome, string liquid, bool fish)
        {
            var explicitBiomes = SiteBiomes.Where(row => row.Key != "shimmer" && (NamesSite(subject, row.Key) ||
                NamesSite(subject, row.Label) || row.Alias?.Split('|').Any(alias => NamesSite(subject, alias)) == true)).ToArray();
            if (explicitBiomes.Length > 0 && !explicitBiomes.Any(row => row.Key == biome)) return false;
            if (NamesSite(subject, "微光") || NamesSite(subject, "shimmer")) return liquid == "shimmer" || biome == "shimmer";
            if (NamesSite(subject, "蜂蜜") || NamesSite(subject, "honey")) return liquid == "honey";
            if (NamesSite(subject, "熔岩") || NamesSite(subject, "岩浆") || NamesSite(subject, "lava")) return liquid == "lava";
            if (NamesSite(subject, "普通水") || NamesSite(subject, "水面") || NamesSite(subject, "水池") || NamesSite(subject, "water"))
                return liquid == "water" || liquid == null && fish;
            return true;
        }

        private static bool NamesSite(string text, string name) => name.Any(c => c > 127) ? text.Contains(name) :
            Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static string ExplicitSiteOrigin(string text)
        {
            if (text.Contains("离我") || text.Contains("我刚才那") || text.Contains("我脚边") || text.Contains("我脚下") ||
                NamesSite(text,"near me") || NamesSite(text,"closest to me") || NamesSite(text,"my previous spot")) return "here";
            if (text.Contains("离你") || text.Contains("你脚边") || text.Contains("你脚下") ||
                NamesSite(text,"closest to you") || NamesSite(text,"near you")) return "companion";
            return null;
        }

        // The accepted task owns the body-side action lease. A previous chat
        // receipt alone cannot renew cancelled or displaced native work.
        private bool RevisionTaskCurrent(Actor actor, Guid taskId)
        {
            if (taskId == Guid.Empty) return true;
            if (actor.TaskWork != null) return actor.TaskWork.Id == taskId && actor.TaskWork.Active;
            return actor.TaskControlId == taskId && actor.Fishing?.OwnerTaskId == taskId &&
                taskLedger.TryGetValue(taskId, out var job) && job.State == "succeeded";
        }

        private bool ReturnTaskCurrent(Actor actor, Guid taskId) => taskId != Guid.Empty &&
            (RevisionTaskCurrent(actor, taskId) || actor.TaskWork == null &&
                taskLatest.TryGetValue((actor.Profile.OwnerId, actor.Profile.Id), out Guid latest) && latest == taskId &&
                taskLedger.TryGetValue(taskId, out var prior) && prior.State == "succeeded" && prior.SurveyPoint.HasValue);

        private bool WithinChatSiteRange(Actor actor, ChatGoal goal, string site) => goal.Radius == 0 ||
            TryChatSiteWithinRange(actor, goal, site, out _);

        private bool TryChatSiteWithinRange(Actor actor, ChatGoal goal, string site, out Point point)
        {
            point = default;
            return TrySiteSpec(actor, goal.Anchor, goal.Biome, goal.Liquid, goal.Purpose, goal.RelativeTo, goal.Reference, goal.Radius, out var spec) &&
                TrySiteCenterReference(actor, goal.Anchor, site, out point) && SiteDistance(spec.Center, point) <= (long)goal.Radius * goal.Radius;
        }

        private static string ChatSiteRangeMiss(ChatGoal goal) => "还没有在指定的 " + goal.Radius + " 格内核实到这个地点。";

        private CompanionTaskOutcome QueryChatGoalSite(ChatRun run, ChatGoal goal, Actor actor)
        {
            if (goal.Coast != null)
                return TaskOutcome("succeeded", (goal.Coast == "left_ocean" ? "左海岸" : "右海岸") + "是本次指定区域，仍需到场核实原版钓位。", 0);
            if (goal.PriorPlace != null)
            {
                if (!CurrentPriorChatPlace(goal, out string name)) return TaskOutcome("failed", "发话时记录的微光池已无法确认。");
                if (!WithinChatSiteRange(actor, goal, goal.PriorPlace)) return TaskOutcome("failed", ChatSiteRangeMiss(goal));
                return TaskOutcome("succeeded", "找到发话时记录的微光池「" + name + "」。", 1, goal.PriorPlace);
            }
            if (goal.Biome == null && goal.Liquid == null && goal.Ore < 0)
            {
                var exact = ExactChatDestinations(goal.Subject, goal.Anchor).Where(site => WithinChatSiteRange(actor, goal, site)).Take(2).ToArray();
                if (exact.Length == 1) return TaskOutcome("succeeded", "找到当前世界的地点「" + goal.Subject + "」。", 1, exact[0]);
                if (goal.Radius > 0) return TaskOutcome("failed", exact.Length == 0 ? ChatSiteRangeMiss(goal) : "指定范围内有同名地点，需要先核对具体位置。");
                return TryGetTaskObservation(TaskIdentity(run.Boundary), "observe_destinations",
                    new Dictionary<string, object> { ["filter"] = goal.Subject }, goal.Anchor);
            }
            return TryGetTaskObservation(TaskIdentity(run.Boundary), "query_sites", ChatSiteSelectors(goal), goal.Anchor);
        }

        private static Dictionary<string, object> ChatSiteSelectors(ChatGoal goal)
        {
            var args = new Dictionary<string, object>
            {
                ["purpose"] = goal.Purpose, ["relative_to"] = goal.RelativeTo
            };
            if (goal.Biome != null) args["biome"] = goal.Biome;
            if (goal.Liquid != null) args["liquid"] = goal.Liquid;
            if (goal.Ore >= 0) args["ore_type"] = goal.Ore;
            if (goal.Reference != null) args["reference"] = goal.Reference;
            if (goal.Radius > 0) args["radius"] = goal.Radius;
            return args;
        }

        private static string SiteChatProgress(ChatGoal goal, CompanionTaskOutcome found)
        {
            string summary = goal.Biome == null && goal.Liquid == null && goal.Ore < 0 ? PlayerChatFact(found.Detail) :
                SiteChatSummary(found, locations: goal.Action == "observe");
            if (goal.Action == "observe" || goal.TaskId != Guid.Empty) return summary;
            return summary.TrimEnd('。') + "。队友还没出发。";
        }

        private string ChatCapabilityOverview()
        {
            var registered = new HashSet<string>(GetTaskCapabilities().Select(tool => tool.Name), StringComparer.Ordinal);
            var categories = new List<string>();
            if (registered.Contains("move_to")) categories.Add("找地点、走到指定位置、跟随或等候");
            if (registered.Contains("fish_at")) categories.Add("有鱼竿、鱼饵和合适钓位时钓鱼");
            if (registered.Contains("mine_area")) categories.Add("按指定矿种和范围开采");
            if (registered.Contains("clear_area")) categories.Add("按指定范围清理可攻击目标");
            if (registered.Contains("craft_item")) categories.Add("检查材料和工作站后制作物品");
            return "我能查看现场、装备和背包，也能" + String.Join("，", categories) + "。具体行动以当前世界和可用物品为准。" +
                "\n可按需要查询背包(query_inventory)、配方(get_game_item_sources)、存档(find_world_memory)、玩法(find_game_skills)。" +
                "\n想查哪项的参数，用 details。玩家明确要完整清单时，才读取 list_capabilities。";
        }

        private static IEnumerable<LlmToolDefinition> GoalRegisteredChatTools() =>
            AllChatTools.Concat(WorldMemoryTools).Concat(GameSkillTools);

        private static bool IsReadChatTool(string operation)
        {
            switch (operation)
            {
                case "list_capabilities": case "describe_capability": case "get_task": case "observe_game":
                case "get_companion_state": case "query_inventory": case "get_action_status": case "observe_world":
                case "find_game_items": case "get_game_item_sources": case "choose_game_strategy":
                case "find_world_memory": case "read_world_memory": case "query_world_materials":
                case "find_game_skills": case "read_game_skill": return true;
                default: return false;
            }
        }

        private static ChatCommand ForwardChatTool(ChatCommand command, string operation, IReadOnlyDictionary<string, object> args) =>
            new ChatCommand
            {
                Run = command.Run, Call = new LlmToolCall(command.Call.Id, operation, "{}", args),
                Cancellation = command.Cancellation, Reply = command.Reply, Operation = command.Operation
            };

        private ChatGoal CurrentChatGoal(ChatRun run)
        {
            var accepted = run.Conversation.Goal;
            var pending = run.Conversation.PendingGoal;
            if (accepted != null && !accepted.Boundary.Equals(run.Boundary)) accepted = null;
            if (pending == null || !pending.Boundary.Equals(run.Boundary)) return accepted;
            if (accepted != null && taskLedger.TryGetValue(accepted.TaskId, out var active) && active.Active) return accepted;
            return pending;
        }

        private string ExplainChatGoal(ChatRun run, ChatGoal goal) => goal.TaskId != Guid.Empty ?
            FormatTaskPublic(GetTask(run.Boundary.Owner, run.Boundary.Profile, goal.TaskId)) :
            goal.Action == "observe" || goal.Progress.Contains("没出发") || goal.Progress.Contains("未受理") || goal.Cancelled ? goal.Progress :
                goal.Progress.TrimEnd('。') + "。队友这次还没出发。";

        private static void CancelUnstartedGoal(ChatSession chat, string progress)
        {
            chat.Proposal = null;
            if (chat.PendingGoal == null) return;
            chat.PendingGoal.Cancelled = true;
            chat.PendingGoal.Progress = progress;
        }

        private static void ReplyToGoal(ChatCommand command, string text, bool official = false, bool repeated = false)
        {
            if (official) Volatile.Write(ref command.Run.OfficialProgress, text);
            command.Reply.TrySetResult(new LlmToolResult(command.Call.Id, text, recoveryFact: official ? ShortChatFact(text) : null,
                repeated: repeated));
        }
    }
}
