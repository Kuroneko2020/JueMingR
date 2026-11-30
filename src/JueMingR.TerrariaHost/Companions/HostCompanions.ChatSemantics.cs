using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Llm;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private static LlmToolDefinition PlayerSemanticsTool => ChatTool("interpret_player_request",
            "只判读最新真实玩家消息及它所指的当前目标，不执行、登记或提出方案。说明、引述、否定假想行为、纯查询和不确定请求用 read。" +
            "明确让队友停止当前实际任务或活动是动作，分别使用 stop_task 或 stop_activity。" +
            "确实委托新效果用 commission；确实要求更改现目标用 revise，并保留不变的效果。" +
            "委托用 effects 写需要实际完成的效果：站在当前点 stand_by，跟随 follow_owner，移动 move_to，钓鱼 fish_at，勘察 investigate_site，回玩家 recall_to_owner；其他用相应能力 ID。" +
            "各效果的 scope 写玩家指定的对象、数量、地点、来源或收尾等条件，例如 destination、biome、liquid、item_type、quantity、amount、target、finish；不要填你打算采用的步骤、工具结果、配方或站位。" +
            "数量写该对象和范围下的委托总量。分别委托的对象或范围各列一项。" +
            "若指示交通，travel 表示明确指定的 required_pylon、建议的 preferred_pylon、禁止的 forbidden_pylon、只走陆路 walk，或明确恢复自动 auto。" +
            "原话指定了哪座晶塔时，用 source_pylon_name 或 destination_pylon_name 照录其实际名称。" +
            "玩家明确说禁止虫洞时用 wormhole=forbid，明确撤销原有禁用才用 wormhole=allow。一般执行一次虫洞用 recall_to_owner 效果。" +
            "对已受理目标，含追问的同目标明确交通建议也可判 revise。地点名加引号仍可作为真实委托的一部分。一次只根据玩家原话判读，下一轮才可提交执行。",
            "\"act\":{\"type\":\"string\",\"enum\":[\"read\",\"commission\",\"revise\"]}," +
            "\"evidence\":{\"type\":\"string\"},\"travel\":" + GoalTravelModes + "," +
            "\"source_pylon_name\":{\"type\":\"string\"},\"destination_pylon_name\":{\"type\":\"string\"}," +
            "\"wormhole\":{\"type\":\"string\",\"enum\":[\"forbid\",\"allow\"]}," +
            "\"effects\":{\"type\":\"array\",\"maxItems\":12,\"items\":{\"type\":\"object\",\"properties\":{" +
            "\"effect\":{\"type\":\"string\"},\"scope\":{\"type\":\"object\"}},\"required\":[\"effect\"],\"additionalProperties\":false}}",
            ",\"required\":[\"act\"]");

        private sealed class PlayerSemantics
        {
            internal string Act { get; }
            internal IReadOnlyList<(string Effect, IReadOnlyDictionary<string, object> Scope)> Effects { get; }
            internal CompanionTravelMethod? Travel { get; }
            internal string SourcePylonName { get; }
            internal string DestinationPylonName { get; }
            internal string WormholePermission { get; }
            internal bool FishingEffect => Effects.Any(grant => grant.Effect == "fish_at");
            internal int? FishingQuantity
            {
                get
                {
                    var fishing = Effects.Where(grant => grant.Effect == "fish_at").ToArray();
                    if (fishing.Length == 0 || fishing.Any(grant => !grant.Scope.TryGetValue("quantity", out var count) ||
                        !(count is int units) || units < (fishing.Length == 1 ? 0 : 1) || units > 100)) return null;
                    return fishing.Sum(grant => (int)grant.Scope["quantity"]);
                }
            }

            internal PlayerSemantics(string act, IReadOnlyList<(string, IReadOnlyDictionary<string, object>)> effects,
                CompanionTravelMethod? travel, string source, string destination, string wormhole)
            { Act = act; Effects = effects; Travel = travel; SourcePylonName = source; DestinationPylonName = destination; WormholePermission = wormhole; }

            internal bool Allows(string effect, IReadOnlyDictionary<string, object> facts)
            {
                return Act != "read" && Effects.Any(grant => grant.Effect == effect &&
                    ScopeMatches(grant.Scope, facts));
            }

            internal object UniqueScopeValue(string effect, string field)
            {
                var values = Effects.Where(grant => grant.Effect == effect && grant.Scope.ContainsKey(field))
                    .Select(grant => grant.Scope[field]).Distinct().Take(2).ToArray();
                return values.Length == 1 ? values[0] : null;
            }

            internal static bool ScopeMatches(IReadOnlyDictionary<string, object> scope, IReadOnlyDictionary<string, object> facts) =>
                scope.All(pair => facts.TryGetValue(pair.Key, out var value) && Equals(value, pair.Value));
        }

        private static IReadOnlyList<LlmToolDefinition> SelectPlayerChatTools(ChatRun run, IReadOnlyList<LlmToolDefinition> all)
        {
            // Freeze the offered tool set before sending each provider request.
            // A call in the same assistant group as the semantic read cannot
            // start executing simply because that read just returned.
            var semantics = run == null ? null : Volatile.Read(ref run.Semantics);
            if (semantics != null && semantics.Act != "read") return all.Where(tool => tool.Name != "interpret_player_request").ToArray();
            var sources = all.Where(tool => tool.Name == "find_game" || semantics == null && tool.Name == "interpret_player_request").ToList();
            if (all.Any(tool => tool.Name == "interpret_goal")) sources.Add(ReadOnlyGoalTool);
            return sources;
        }

        private static readonly LlmToolDefinition ReadOnlyGoalTool = ChatTool("interpret_goal",
            "只读追问当前进度(status)、找地点(locate)或普通聊天(chat)。",
            "\"intent\":{\"type\":\"string\",\"enum\":[\"chat\",\"status\",\"locate\"]},\"subject\":{\"type\":\"string\"}," +
            "\"biome\":{\"type\":\"string\"},\"liquid\":{\"type\":\"string\"},\"relative_to\":{\"type\":\"string\"}," +
            "\"reference\":{\"type\":\"string\"},\"purpose\":{\"type\":\"string\"},\"radius\":{\"type\":\"integer\"}," +
            "\"material\":{\"type\":\"string\"}", ",\"required\":[\"intent\"]");

        private void ReadPlayerSemantics(ChatCommand command)
        {
            var args = command.Call.Arguments;
            var run = command.Run;
            if (run.ResumeGoal != null || run.Semantics != null ||
                !ChatFields(args, "act", "evidence", "effects", "travel", "source_pylon_name", "destination_pylon_name", "wormhole") ||
                !ChatString(args, "act", 10, out var act) || act != "read" && act != "commission" && act != "revise" ||
                !ChatString(args, "evidence", MaxChatText, out var evidence) ||
                !ChatString(args, "travel", 24, out var method) || !TryGoalTravelMethod(method, out var travel) ||
                !ChatString(args, "source_pylon_name", 64, out var source) ||
                !ChatString(args, "destination_pylon_name", 64, out var destination) ||
                !ChatString(args, "wormhole", 6, out var wormhole) || wormhole != null && wormhole != "forbid" && wormhole != "allow" ||
                (source != null || destination != null) && travel != CompanionTravelMethod.RequirePylon &&
                    travel != CompanionTravelMethod.PreferPylon ||
                source != null && !run.Authority.ContainsRaw(source) || destination != null && !run.Authority.ContainsRaw(destination) ||
                act != "read" && !run.Authority.ContainsRaw(evidence) ||
                act == "revise" && run.GoalAtSend == Guid.Empty)
            { RejectChatTool(command, "请只判读并引用本条玩家消息。"); return; }
            var effects = new List<(string, IReadOnlyDictionary<string, object>)>();
            if (args.TryGetValue("effects", out var raw))
            {
                if (!(raw is IReadOnlyList<object> rows) || rows.Count > 12)
                { RejectChatTool(command, "玩家委托效果参数无效。"); return; }
                foreach (var row in rows)
                {
                    if (!(row is IReadOnlyDictionary<string, object> record) || !ChatFields(record, "effect", "scope") ||
                        !ChatString(record, "effect", 64, out var effect) || effect == null ||
                        !ChatCapabilities().TryGetValue(effect, out var operation) || operation.Kind == ChatCapabilityKind.Observation)
                    { RejectChatTool(command, "委托效果必须使用游戏中已登记的操作。"); return; }
                    var scope = NoOperationArguments;
                    if (record.TryGetValue("scope", out var declared))
                    {
                        if (!(declared is IReadOnlyDictionary<string, object> map) || map.Count > 16 ||
                            map.Any(pair => !(pair.Value is bool || pair.Value is int ||
                                pair.Value is string value && value.Length <= 160)))
                        { RejectChatTool(command, "委托效果范围无效。"); return; }
                        scope = map;
                    }
                    effects.Add((effect == "use_item_once" ? "use_item" : effect == "manual_recall" ? "recall_to_owner" :
                        ProposedEffect(effect, scope), scope));
                }
            }
            if (act == "read" && (effects.Count != 0 || method != null || wormhole != null) ||
                act == "commission" && effects.Count == 0 || act == "revise" && effects.Count == 0 && method == null && wormhole == null)
            { RejectChatTool(command, "判读与所列效果不一致。"); return; }

            // The source is this already-bound game-thread message. Tool
            // outputs cannot add authority or alter a sealed interpretation.
            Volatile.Write(ref run.Semantics, new PlayerSemantics(act, effects,
                method == null ? (CompanionTravelMethod?)null : travel, source, destination, wormhole));
            CompleteChatQuery(command, act == "read" ? "当前玩家消息只读，请查询或回复。" :
                "已独立判读玩家本句的效果范围。接下来可以提出执行方案，由游戏核对目标、条件和资源。", show: false);
        }

        private bool PlayerAllowsPlan(ChatRun run, IReadOnlyList<CompanionTaskStep> steps, bool complete = false)
        {
            var permission = run.Semantics;
            if (permission == null || permission.Act == "read") return false;
            var work = new List<(string Operation, IReadOnlyDictionary<string, object> Args, int Repeat)>();
            for (int index = 0; index < steps.Count; index++)
            {
                var step = steps[index];
                if (IsGoalObservation(step)) continue;
                if (step.Operation == "move_to" && step.Repeat == 1 && step.Each.Count == 0 && step.Condition == null &&
                    index + 1 < steps.Count && IsApproachForPhysicalWork(step, steps[index + 1]) &&
                    !permission.Allows(step.Operation, step.Arguments)) continue;
                if (step.Each.Count == 0)
                    work.Add((step.Operation, step.Arguments, step.Repeat));
                else foreach (var binding in step.Each)
                    work.Add((step.Operation, MergeTaskArguments(step.Arguments, binding), 1));
            }

            if (Match(work)) return true;
            // A bounded catch can be split at the same site. The cumulative
            // quantity remains the obligation, even if each native step catches less.
            var fishing = work.Where(part => ProposedEffect(part.Operation, part.Args) == "fish_at" &&
                part.Repeat == 1 && part.Args.TryGetValue("quantity", out var count) && count is int quantity && quantity > 0).ToList();
            if (fishing.Count < 2) return false;
            foreach (var part in fishing) work.Remove(part);
            foreach (var group in fishing.GroupBy(part => PlanFingerprint(new[] { new CompanionTaskStep(part.Operation,
                part.Args.Where(field => field.Key != "quantity").ToDictionary(field => field.Key, field => field.Value)) })))
            {
                var first = group.First();
                long total = group.Sum(part => (long)(int)part.Args["quantity"]);
                if (total > Int32.MaxValue) return false;
                var facts = first.Args.ToDictionary(field => field.Key, field => field.Value);
                facts["quantity"] = (int)total;
                work.Add((first.Operation, facts, 1));
            }
            return Match(work);

            // A seal is spent by one concrete effect, including each expanded
            // binding. Find a distinct match even if a broad grant overlaps a
            // more specific grant later in the plan.
            bool Match(List<(string Operation, IReadOnlyDictionary<string, object> Args, int Repeat)> group)
            {
                if (group.Count > permission.Effects.Count || complete && group.Count != permission.Effects.Count) return false;
                var demands = group.Select(part => MatchingEffectGrants(permission, part.Operation, part.Args, part.Repeat, complete)).ToArray();
                var assigned = Enumerable.Repeat(-1, permission.Effects.Count).ToArray();
                for (int demand = 0; demand < demands.Length; demand++)
                    if (!AssignEffectGrant(demands, demand, assigned, new bool[assigned.Length])) return false;
                return true;
            }
        }

        private static bool AssignEffectGrant(IReadOnlyList<int[]> demands, int demand, int[] assigned, bool[] seen)
        {
            foreach (int grant in demands[demand])
            {
                if (seen[grant]) continue;
                seen[grant] = true;
                if (assigned[grant] != -1 && !AssignEffectGrant(demands, assigned[grant], assigned, seen)) continue;
                assigned[grant] = demand;
                return true;
            }
            return false;
        }

        private static bool IsApproachForPhysicalWork(CompanionTaskStep move, CompanionTaskStep work)
        {
            if (work.Each.Count != 0 || work.Repeat != 1 || work.Condition != null) return false;
            string reference = StepText(move.Arguments, "reference");
            string moveDestination = StepText(move.Arguments, "destination");
            if (reference == null) return false;
            bool siteMove = IsSiteDestination(moveDestination, reference);

            // Only the selector actually consumed by both native operations
            // can make the approach part of the same effect. A search center
            // or a reference ignored by a send-point destination cannot.
            if (work.Operation == "investigate_site") return siteMove && reference == StepText(work.Arguments, "site");
            if (work.Operation != "fish_at" || reference != StepText(work.Arguments, "reference")) return false;
            string fishingDestination = StepText(work.Arguments, "destination");
            return siteMove ? IsSiteDestination(fishingDestination, reference) : moveDestination == fishingDestination &&
                (moveDestination == "reference" || moveDestination == "marker" || moveDestination == "memory");
        }

        private static string ProposedEffect(string operation, IReadOnlyDictionary<string, object> arguments)
        {
            if (operation != "investigate_site") return operation;
            switch (StepText(arguments, "finish"))
            {
                case "fish": return "fish_at";
                case "stay": return "stand_by";
                case "arrive": return "move_to";
                default: return "investigate_site";
            }
        }

        private bool IsReadPlayerChatCall(LlmToolCall call) => call.Name == "find_game" ||
            call.Name == "interpret_goal" && (StepText(call.Arguments, "intent") == "chat" ||
                StepText(call.Arguments, "intent") == "status" || StepText(call.Arguments, "intent") == "locate") ||
            ChatCapabilities().TryGetValue(call.Name, out var entry) &&
                entry.Effect(call.Arguments) == ChatCapabilityKind.Observation;

        private static bool AllowsDirectPlayerEffect(ChatRun run, string operation, IReadOnlyDictionary<string, object> args)
        {
            var semantic = run.Semantics;
            if (semantic == null) return false;
            if (semantic.Allows(operation == "manual_recall" ? "recall_to_owner" : operation, args)) return true;
            if (operation == "set_behavior" && !args.ContainsKey("attack"))
            {
                string mode = StepText(args, "mode");
                return mode == "follow" && semantic.Allows("follow_owner", NoOperationArguments) ||
                    mode == "stay" && semantic.Allows("stand_by", NoOperationArguments);
            }
            if (operation != "start_fishing") return false;
            var here = args.ToDictionary(field => field.Key, field => field.Value);
            here["destination"] = "here";
            return semantic.Allows("fish_at", here);
        }

        private static bool AllowsSiteEffect(ChatRun run, string action, string subject, string biome, string liquid,
            string finish, int quantity, int radius, string relative, int itemType, bool requireSelector = false)
        {
            var facts = new Dictionary<string, object>
            {
                ["subject"] = subject, ["biome"] = biome, ["liquid"] = liquid,
                ["finish"] = finish, ["quantity"] = quantity, ["radius"] = radius,
                ["relative_to"] = relative, ["item_type"] = itemType, ["destination"] = "site"
            };
            var semantic = run.Semantics;
            string effect = SiteSemanticEffect(action);
            bool allows = requireSelector ? semantic != null && semantic.Act != "read" && semantic.Effects.Any(grant =>
                grant.Effect == effect && (grant.Scope.ContainsKey("biome") && biome != null ||
                    grant.Scope.ContainsKey("liquid") && liquid != null) && PlayerSemantics.ScopeMatches(grant.Scope, facts)) :
                semantic?.Allows(effect, facts) == true;
            return allows &&
                (finish != "stay" || action == "stay" ||
                    Equals(semantic.UniqueScopeValue(effect, "finish"), "stay") || semantic.Allows("stand_by", facts));
        }

        private static string SiteSemanticEffect(string action) => action == "fish" ? "fish_at" : action == "stay" ? "stand_by" :
            action == "survey" ? "investigate_site" : "move_to";

        private static int[] MatchingEffectGrants(PlayerSemantics permission, string operation,
            IReadOnlyDictionary<string, object> args, int repeat, bool complete)
        {
            if (repeat > 1 && operation != "use_item" && operation != "craft_item" && operation != "transfer_item" &&
                operation != "buy_item" && operation != "sell_item" && operation != "world_use") return Array.Empty<int>();
            var facts = args;
            string effect = ProposedEffect(operation, args);
            if (repeat > 1 || operation == "use_item" || effect == "fish_at" && operation == "investigate_site")
            {
                var totals = args.ToDictionary(field => field.Key, field => field.Value);
                foreach (string field in new[] { "amount", "quantity", "count" })
                    if (args.TryGetValue(field, out var count) && count is int units)
                    {
                        long total = (long)units * repeat;
                        if (total > Int32.MaxValue) return Array.Empty<int>();
                        totals[field] = (int)total;
                    }
                if (operation == "use_item") totals["quantity"] = repeat;
                if (effect == "fish_at" && operation == "investigate_site" && StepText(args, "relative_to") == "here")
                    totals["destination"] = "here";
                facts = totals;
            }
            return Enumerable.Range(0, permission.Effects.Count).Where(index =>
            {
                var grant = permission.Effects[index];
                if (grant.Effect != effect) return false;
                if (repeat > 1 && operation == "transfer_item" &&
                    (!grant.Scope.TryGetValue("amount", out var authorized) || !(authorized is int))) return false;
                if (effect == "fish_at" && !complete && grant.Scope.TryGetValue("quantity", out var limit) && limit is int cap && cap > 0 &&
                    facts.TryGetValue("quantity", out var quantity) && quantity is int count && count > 0 && count <= cap)
                    return grant.Scope.Where(field => field.Key != "quantity").All(field =>
                        facts.TryGetValue(field.Key, out var actual) && Equals(field.Value, actual));
                return PlayerSemantics.ScopeMatches(grant.Scope, facts);
            }).ToArray();
        }
    }
}
