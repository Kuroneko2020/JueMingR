using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JueMingR.Infrastructure.Llm;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Llm;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCompanionGoalChecks
    {
        internal static void Run(object host, CompanionProfile profile, Player body, Action tick)
        {
            var fixture = NativeCompanionChatChecks.Attach(host);
            fixture.Remote.CompatibilityAdapter = false;
            var behavior = profile.Behavior;
            try
            {
                object View() => Call(host, "GetChat", profile.OwnerId, profile.Id);
                CompanionTaskSnapshot Card() => (CompanionTaskSnapshot)GetOptional(View(), "Task");
                bool Idle() => !(bool)Get(View(), "IsRunning");
                void Poll(Func<bool> predicate) => NativeQuickItemChecks.Until(() =>
                {
                    Call(host, "PumpChat");
                    return predicate();
                });
                void Send(string text)
                {
                    var args = new object[] { profile.OwnerId, profile.Id, text, null };
                    Require((bool)Call(host, "SendChat", args), "public goal chat admitted: " + args[3]);
                }
                Poll(() => (bool)Get(View(), "CanSend"));

                LlmToolResult[] replies = null;
                var actions = new[] { Tool("move-details", "find_game", ("kind", "details"), ("operation", "move_to")),
                    Tool("craft-details", "find_game", ("kind", "details"), ("operation", "craft_item")),
                    Tool("task-details", "find_game", ("kind", "details"), ("operation", "get_task")),
                    Tool("wrong-kind", "start_local_task", ("operation", "get_task")) };
                fixture.Remote.Reply = request =>
                {
                    if (request.Messages.Last().Kind == LlmMessageKind.User) CheckPublicProtocolShape(request);
                    return Task.FromResult(Reply(request, actions, result => replies = result));
                };
                Send("队友能做哪些事？");
                Poll(Idle);
                Require(replies?.Length == 4 && replies[0].Output.Contains("start_local_task {\"operation\":\"move_to\"") &&
                    replies[1].Output.Contains("start_local_task {\"operation\":\"craft_item\"") &&
                    replies[2].Output.Contains("find_game {\"kind\":\"tool\",\"operation\":\"get_task\"") &&
                    replies[3].IsError && replies[3].Output.Contains("只读"),
                    "discovery and routing use the public operation names and distinguish a wrong category");

                var previous = Card()?.TaskId;
                var coast = Tool("wrong-coast", "start_local_task", ("operation", "move_to"),
                    ("arguments", Args(("destination", "right_ocean"))));
                fixture.Remote.Reply = request => Task.FromResult(Reply(request, new[] { coast }, result => replies = result));
                Send("去左海岸。");
                Poll(Idle);
                Require(replies[0].IsError && Card()?.TaskId == previous, "a direct native operation cannot substitute the opposite coast");
                Send("请解释原话：『去右海岸』。");
                Poll(Idle);
                Require(replies[0].IsError && Card()?.TaskId == previous, "quoted words are not a gameplay commission");

                var coastGoal = Tool("fish-goal", "interpret_goal", ("intent", "commission"), ("subject", "左海岸"),
                    ("action", "fish"), ("quantity", 3), ("finish", "return"), ("forbid_wormhole", true));
                fixture.Remote.Reply = request => Task.FromResult(Reply(request, new[] { coastGoal, Tool("start-fish", "start_local_task") },
                    result => replies = result));
                Send("去左海岸钓三条鱼，然后回来，别用虫洞药水。");
                Poll(Idle);
                var actor = Call(host, "Owned", body);
                object coastalWork = Get(actor, "TaskWork");
                var coastalPlan = ((IEnumerable<CompanionTaskStep>)Get(coastalWork, "Steps")).ToArray();
                Require(replies?.Length == 2 && replies.All(result => !result.IsError) && coastalPlan.Length == 2 &&
                    coastalPlan[0].Operation == "fish_at" && Equals(coastalPlan[0].Arguments["quantity"], 3) &&
                    Equals(coastalPlan[0].Arguments["destination"], "left_ocean") &&
                    coastalPlan[1].Operation == "move_to" && Equals(coastalPlan[1].Arguments["destination"], "owner") &&
                    (bool)Get(coastalWork, "ForbidWormhole"),
                    "the admitted real task keeps the coast, quantity, no-wormhole rule and return leg");
                Require((bool)Call(host, "StopChatTask", profile.OwnerId, profile.Id, Card().TaskId), "explicit task stop retires native fishing work");

                var make = Tool("make-direct", "start_local_task", ("operation", "craft_item"),
                    ("arguments", Args(("item_type", (int)ItemID.WoodenSword), ("amount", 1))));
                fixture.Remote.Reply = request => Task.FromResult(Reply(request, new[] { make }, result => replies = result));
                Send("制作一把木剑。");
                Poll(Idle);
                Require(replies?.Length == 1 && !replies[0].IsError && Card()?.State == "accepted",
                    "the resource capability from details submits directly to its real native task: " +
                    (replies?.LastOrDefault()?.Output ?? "") + " / " + Card()?.State);
                Require((bool)Call(host, "StopChatTask", profile.OwnerId, profile.Id, Card().TaskId), "direct resource admission can be stopped");

                var wait = Args(("operation", "stand_by"));
                var follow = Args(("operation", "follow_owner"));
                var checkLandmark = Args(("operation", "observe_destinations"));
                var left = Args(("operation", "move_to"), ("arguments", Args(("destination", "left_ocean"))));
                var craftThree = Args(("operation", "craft_item"), ("arguments", Args(("item_type", (int)ItemID.Torch), ("amount", 3))));
                LlmToolCall WithAlternative(object[] required, object[] option) => Tool("candidate", "interpret_goal",
                    ("intent", "plan"), ("subject", "完成操作后待命"), ("requirements", new object[]
                    { Args(("id", "到场后待命"), ("steps", required), ("alternatives", new object[] { option })) }));
                void TestPlan(string text, params LlmToolCall[] calls)
                {
                    fixture.Remote.Reply = request => Task.FromResult(Reply(request, calls, result => replies = result));
                    Send(text);
                    Poll(Idle);
                }
                var lastAdmission = Card()?.TaskId;
                TestPlan("去左海岸等我。", WithAlternative(new object[] { left, wait }, new object[] { wait }));
                Require(replies?.Single().IsError == true && Card()?.TaskId == lastAdmission,
                    "an alternate that finishes waiting here cannot meet the registered left-ocean requirement");
                TestPlan("制作三支火把，然后原地等我。", WithAlternative(new object[] { craftThree, wait }, new object[] { wait }));
                Require(replies?.Single().IsError == true && Card()?.TaskId == lastAdmission,
                    "an alternate cannot discard a quantity-bearing action before its final standby");
                var leftWithObservation = new object[] { checkLandmark, left, wait };
                TestPlan("去左海岸等我。", WithAlternative(new object[] { left, wait }, leftWithObservation),
                    Tool("submit-candidate", "start_local_task", ("steps", leftWithObservation)));
                var matched = (IReadOnlyList<CompanionTaskStep>)Get(Get(actor, "TaskWork"), "Steps");
                Require(replies?.Length == 2 && replies.All(reply => !reply.IsError) && matched.Count == 3 &&
                    matched[0].Operation == "observe_destinations" && Equals(matched[1].Arguments["destination"], "left_ocean"),
                    "a read-only preparation can vary while the accepted request still travels to the required location");
                Require((bool)Call(host, "StopChatTask", profile.OwnerId, profile.Id, Card().TaskId), "the accepted route probe can retire before walking");

                LlmToolCall Restricted(object step) => Tool("restrict-wormhole", "interpret_goal", ("intent", "plan"),
                    ("subject", "处理指定物品"), ("forbid_wormhole", true),
                    ("requirements", new object[] { Args(("id", "操作物品"), ("steps", new[] { step })) }));
                var potion = Args(("item_type", (int)ItemID.WormholePotion));
                var spendWormhole = Args(("operation", "use_item"), ("arguments", potion));
                var boundWormhole = Args(("operation", "use_item"),
                    ("arguments", Args(("item_type", (int)ItemID.WoodenSword))), ("each", new object[] { potion }));
                var transferWormhole = Args(("operation", "transfer_item"),
                    ("arguments", Args(("source", "self_inventory"), ("destination", "self_safe"), ("amount", 1))),
                    ("each", new object[] { potion }));
                foreach (var spend in new[] { spendWormhole, boundWormhole })
                {
                    TestPlan("处理一下背包里的虫洞药水，但别用掉。", Restricted(spend));
                    Require(replies?.Single().IsError == true && replies[0].Output.Contains("禁止"),
                        "the restriction checks native integer parameters, including the effective each binding");
                }
                TestPlan("把背包里的虫洞药水移到保险箱，别用掉。", Restricted(transferWormhole),
                    Tool("submit-transfer", "start_local_task", ("steps", new object[] { transferWormhole })));
                Require(replies?.Length == 2 && replies.All(reply => !reply.IsError) && Card()?.State == "accepted",
                    "moving a potion to the companion's own storage remains permissible under the no-use restriction");
                Require((bool)Call(host, "StopChatTask", profile.OwnerId, profile.Id, Card().TaskId), "the accepted transfer probe can retire before moving an item");

                var stages = new object[] { Args(("id", "先等"), ("steps", new object[] { wait })),
                    Args(("id", "然后跟随"), ("steps", new object[] { follow })) };
                var declare = Tool("declare", "interpret_goal", ("intent", "plan"), ("subject", "先等再跟随"), ("requirements", stages));
                var first = Tool("start-first", "start_local_task", ("steps", new object[] { wait }));
                var revisedSteps = new object[] { checkLandmark, follow };
                var last = Tool("start-last", "start_local_task", ("steps", revisedSteps));
                bool replanned = false;
                fixture.Remote.Reply = request =>
                {
                    if (request.Messages.Last().Kind == LlmMessageKind.ToolResults) return Task.FromResult(Reply(request, null, result => replies = result));
                    if (request.PlayerText == null)
                    {
                        replanned = request.Instructions.Contains("然后跟随") && request.Instructions.Contains("当前阶段已完成");
                        return Task.FromResult(Calls(last));
                    }
                    return Task.FromResult(Calls(declare, first));
                };
                Send("你先在原地等一下，再跟着我。");
                Poll(Idle);
                var started = Card();
                Require(started?.GoalId != Guid.Empty && started?.State == "accepted", "an ordered goal has a native task identity");
                LlmToolCall Revise(string id) => Tool("revise-future", "interpret_goal", ("intent", "revise"),
                    ("goal_id", started.GoalId.ToString("N")), ("subject", "修改后续要求"),
                    ("requirements", new object[] { Args(("id", id), ("steps", revisedSteps)) }));
                var revisionReply = fixture.Remote.Reply;
                TestPlan("后续先看一下地标，再跟着我。", Revise("替换整个任务"));
                Require(replies?.Single().IsError == true && Card()?.TaskId == started.TaskId,
                    "a revision cannot replace unnamed future requirements or release admitted work");
                TestPlan("把后续跟随改为先查一下地标，再跟着我。", Revise("然后跟随"));
                Require(replies?.Single().IsError == false && Card()?.TaskId == started.TaskId,
                    "a single named future requirement can change while the admitted first stage retains its task identity");
                fixture.Remote.Reply = revisionReply;
                NativeQuickItemChecks.Until(() =>
                {
                    tick();
                    var task = Card();
                    return task?.GoalId == started.GoalId && task.TaskId != started.TaskId && task.State == "succeeded";
                });
                Require(replanned && Card().GoalId == started.GoalId, "the native success starts the next ordered requirement under the same goal");
                Require(Call(host, "RestartChatContext", profile.OwnerId, profile.Id) is bool restarted && restarted &&
                    Card()?.GoalId == started.GoalId, "a new model context retains the current native goal facts");

                var final = new TaskCompletionSource<LlmTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool statusRead = false;
                fixture.Remote.Reply = request =>
                {
                    if (request.Messages.Last().Kind != LlmMessageKind.ToolResults)
                        return Task.FromResult(Calls(Tool("status", "find_game", ("kind", "tool"), ("operation", "get_task"))));
                    statusRead = request.Messages.Last().Results.Single().Output.Contains("succeeded");
                    return final.Task;
                };
                Send("为什么在跟随？");
                Poll(() => statusRead);
                var following = Card();
                Call(host, "StopTask", profile.OwnerId, profile.Id, (Guid?)following.TaskId);
                final.SetResult(new LlmTurn("因为刚才的任务安排了跟随。", Array.Empty<LlmToolCall>(), "{}"));
                Poll(Idle);
                var history = (IReadOnlyList<LlmHistoryEntry>)Get(View(), "Entries");
                Require(Card()?.State == "cancelled" && history.Any(entry => entry.Kind == "action" && entry.Text.Contains("已停止")) &&
                    history.Any(entry => entry.Kind == "assistant" && entry.Text.Contains("因为刚才的任务安排了跟随") && entry.Text.Contains("回复生成时的状态")),
                    "the final explanation survives while the authoritative task card refreshes across delayed model output");
                CheckMaterialWake(body, fixture.Remote, tick, Poll, Idle, Card, Send);
            }
            finally
            {
                Call(host, "SetBehavior", profile.Id, behavior);
                fixture.Restore();
            }
        }

        private static LlmTurn Reply(LlmRequest request, LlmToolCall[] calls, Action<LlmToolResult[]> receive)
        {
            var last = request.Messages.Last();
            if (last.Kind != LlmMessageKind.ToolResults) return Calls(calls);
            receive(last.Results.ToArray());
            return new LlmTurn("已读取队友情况。", Array.Empty<LlmToolCall>(), "{}");
        }

        private static void CheckMaterialWake(Player body, NativeCompanionChatChecks.Transport transport, Action tick,
            Action<Func<bool>> poll, Func<bool> idle, Func<CompanionTaskSnapshot> card, Action<string> send)
        {
            var inventory = body.inventory.ToArray();
            int selected = body.selectedItem;
            try
            {
                for (int i = 0; i < body.inventory.Length; i++) body.inventory[i] = new Item();
                body.inventory[0] = new Item(ItemID.DirtBlock);
                body.selectedItemState.Select(0);
                body.selectedItemState.Update();

                var craft = Tool("craft-torch", "start_local_task", ("operation", "craft_item"),
                    ("arguments", Args(("item_type", (int)ItemID.Torch), ("amount", 3))));
                int diagnostics = 0;
                transport.Reply = request =>
                {
                    if (request.Messages.Last().Kind == LlmMessageKind.ToolResults)
                        return Task.FromResult(Reply(request, null, _ => { }));
                    if (request.PlayerText != null) return Task.FromResult(Calls(craft));
                    if (System.Threading.Interlocked.Increment(ref diagnostics) == 1)
                        return Task.FromResult(new LlmTurn("需要先补齐制作材料。", Array.Empty<LlmToolCall>(), "{}"));
                    return Task.FromResult(Calls(craft));
                };
                send("制作三支火把。");
                poll(idle);
                var accepted = card();
                NativeQuickItemChecks.Until(() => { tick(); return idle() && System.Threading.Volatile.Read(ref diagnostics) == 1; });
                Require(card()?.State == "failed" && card()?.TaskId == accepted.TaskId && body.inventory.All(item => item.type != ItemID.Torch),
                    "a genuine missing-material outcome asks once and cannot manufacture a torch");
                for (int i = 0; i < 302; i++) tick();
                Require(System.Threading.Volatile.Read(ref diagnostics) == 1, "an unchanged native shortage does not issue another model request");

                body.inventory[10] = new Item(ItemID.Wood);
                body.inventory[11] = new Item(ItemID.Gel);
                NativeQuickItemChecks.Until(() =>
                {
                    tick();
                    return idle() && card()?.GoalId == accepted.GoalId && card()?.TaskId != accepted.TaskId && card()?.State == "succeeded";
                });
                Require(System.Threading.Volatile.Read(ref diagnostics) == 2 &&
                    body.inventory.Where(item => item.type == ItemID.Torch).Sum(item => item.stack) == 3,
                    "actual recipe material makes the same goal actionable once and yields native inventory output");
                Console.WriteLine("PASS public companion goals: three protocols, scoped tasks, native continuation, current facts and materials replan.");
            }
            finally
            {
                Array.Copy(inventory, body.inventory, inventory.Length);
                body.selectedItemState.Select(selected);
                body.selectedItemState.Update();
            }
        }

        private static void CheckPublicProtocolShape(LlmRequest request)
        {
            var assembly = typeof(LlmHttpTransport).Assembly;
            var protocolFactory = assembly.GetType("JueMingR.Infrastructure.Llm.LlmProtocol", true).GetMethod("For");
            var json = assembly.GetType("JueMingR.Infrastructure.Llm.LlmJson", true);
            var callArgs = Args(("operation", "move_to"), ("arguments", Args(("destination", "left_ocean"))));
            var write = json.GetMethod("Write");
            string serialized = (string)write.Invoke(null, new object[] { callArgs });
            var function = Args(("name", "start_local_task"), ("arguments", serialized));
            foreach (string presetId in new[] { "deepseek_official_chat", "openai_official_responses", "claude_official_messages" })
            {
                var preset = LlmPresetCatalog.Load().Single(entry => entry.Id == presetId);
                var options = new LlmConnectionSettings { Model = "public-contract-fixture", Protocol = preset.Protocol };
                var connection = new LlmConnectionSnapshot(Guid.NewGuid(), presetId, options, preset, null, new Uri(preset.BaseUrl), null);
                var protocol = protocolFactory.Invoke(null, new object[] { preset.Protocol, false });
                var encoded = (Dictionary<string, object>)protocol.GetType().GetMethod("Encode").Invoke(protocol,
                    new object[] { connection, options, request });
                var tools = ((IEnumerable<object>)encoded["tools"]).Cast<Dictionary<string, object>>().Select(entry =>
                    preset.Protocol == "openai_chat" ? (Dictionary<string, object>)entry["function"] : entry);
                var start = tools.Single(entry => Equals(entry["name"], "start_local_task"));
                string schema = (string)write.Invoke(null,
                    new[] { start[preset.Protocol == "anthropic_messages" ? "input_schema" : "parameters"] });
                Require(schema.Contains("\"operation\"") && schema.Contains("\"arguments\"") && schema.Contains("\"steps\""),
                    "actual " + preset.Protocol + " wire advertises the same public task contract");

                object sample;
                if (preset.Protocol == "openai_chat")
                {
                    var tool = Args(("id", "move"), ("type", "function"), ("function", function));
                    var message = Args(("role", "assistant"), ("tool_calls", new object[] { tool }));
                    sample = Args(("choices", new object[] { Args(("finish_reason", "tool_calls"), ("message", message)) }));
                }
                else if (preset.Protocol == "openai_responses")
                    sample = Args(("status", "completed"), ("output", new object[] { Args(("type", "function_call"),
                        ("id", "item-move"), ("call_id", "move"), ("name", "start_local_task"), ("arguments", serialized), ("status", "completed")) }));
                else
                    sample = Args(("stop_reason", "tool_use"), ("content", new object[] {
                        Args(("type", "tool_use"), ("id", "move"), ("name", "start_local_task"), ("input", callArgs)) }));
                var turn = (LlmTurn)protocol.GetType().GetMethod("Decode").Invoke(protocol, new[] { sample });
                var decoded = turn.ToolCalls.Single();
                Require(decoded.Name == "start_local_task" && Equals(decoded.Arguments["operation"], "move_to") &&
                    Equals(((IReadOnlyDictionary<string, object>)decoded.Arguments["arguments"])["destination"], "left_ocean"),
                    "actual " + preset.Protocol + " decode keeps the direct action and typed destination without a wrapper");
            }
        }

        private static LlmTurn Calls(params LlmToolCall[] calls) => new LlmTurn("", calls, "{}");
        private static LlmToolCall Tool(string id, string name, params (string Key, object Value)[] fields) =>
            new LlmToolCall(id, name, "{}", Args(fields));
        private static Dictionary<string, object> Args(params (string Key, object Value)[] fields) =>
            fields.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
    }
}
