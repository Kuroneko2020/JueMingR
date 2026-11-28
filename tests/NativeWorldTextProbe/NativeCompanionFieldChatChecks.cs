using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JueMingR.Features.Llm;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Llm;
using Microsoft.Xna.Framework;
using Terraria;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCompanionFieldChatChecks
    {
        private const string ShimmerExact = "你去微光等我";
        private const string FishExact = "你去最近的沙漠水池钓鱼";

        internal static void CheckShimmer(object host, Player body, Action step, Rectangle pool)
        {
            using (var chat = new FieldChat(host, body, step))
            {
                const string heldOut = "我随后过去，你先在那汪发紫光的水边歇一会儿。";
                var origin = body.Bottom;
                var velocity = body.velocity;
                CheckSameTurnSiteRefresh(host, chat, pool);
                CheckSameSummarySiteProgress(host, chat, pool);
                var previous = chat.Current?.TaskId;
                var where = chat.Send("微光在哪儿？", new[] { Goal("locate", "微光", liquid: "shimmer"), Sites(), Start() });
                Require(where[1].Output.Contains("微光液体") && where[2].IsError && chat.Current?.TaskId == previous && body.Bottom == origin,
                    "a real Shimmer observation is available to a where-question without authorizing a move");

                void Stand(string raw, string subject, string cue)
                {
                    chat.Commission(raw, Goal("commission", subject, raw, "stay", cue, liquid: "shimmer"), "微光液体");
                    var arrived = chat.Finish(420);
                    var feet = body.Bottom;
                    Require(arrived.State == "succeeded" && arrived.Attempts.Last().Detail.Contains("留在这里等候") &&
                        Math.Abs(feet.X - origin.X) >= 16 && Math.Abs(feet.X / 16f - 82) < 11 && chat.ActionReceipt("留在这里等候"),
                        "normal chat leads to actual Shimmer footing and a visible standby receipt: " + raw + " / " + Details(arrived));
                    for (int i = 0; i < 16; i++) step();
                    Require(Vector2.DistanceSquared(feet, body.Bottom) < 16, "the actor stays after the native arrival receipt");
                    chat.ClearTask();
                    body.Bottom = origin;
                    body.velocity = velocity;
                    Call(Get(chat.Actor, "Behavior"), "PositionChanged", body);
                    Console.WriteLine("PASS normal SendChat -> Shimmer standby: " + raw + " / " + Details(arrived));
                }

                Stand(ShimmerExact, "微光", "等我");
                Stand(heldOut, "那汪发紫光的水边", "歇一会儿");
            }
        }

        private static void CheckSameTurnSiteRefresh(object host, FieldChat chat, Rectangle pool)
        {
            var liquid = new List<(Tile Tile, byte Amount)>();
            for (int y = pool.Top; y < pool.Bottom; y++)
                for (int x = pool.Left; x < pool.Right; x++) liquid.Add((Main.tile[x, y], Main.tile[x, y].liquid));
            var memory = Get(host, "SharedWorldMemory");
            var before = chat.Current?.TaskId;
            try
            {
                var goal = Goal("locate", "微光", liquid: "shimmer");
                goal.Arguments["radius"] = 20;
                var results = chat.Send("我想知道你附近半径20格内的微光在哪里？", new[] { goal, Sites(), Sites(), Sites() },
                    changeScene: () =>
                    {
                        foreach (var cell in liquid) cell.Tile.liquid = 0;
                        Call(memory, "Mark", pool, true);
                    });
                Require(results[1].Output.Contains("已见到液体") && !results[1].Repeated && !results[2].Repeated &&
                    !results[2].Output.Contains("已见到液体") && results[2].Output != results[1].Output &&
                    results[3].Repeated && results[3].Output == results[2].Output && chat.QueryReceipts == 2 && chat.Current?.TaskId == before,
                    "same-turn bounded site query refreshes after the actual pool drains, then suppresses the unchanged query card: " +
                    String.Join(" | ", results.Skip(1).Select(result => result.Repeated + " " + result.Output)));
                Console.WriteLine("PASS same player message: real Shimmer drains, bounded site result refreshes, identical repeat has no new visible receipt.");
            }
            finally
            {
                foreach (var cell in liquid) cell.Tile.liquid = cell.Amount;
                Call(memory, "Mark", pool, true);
            }
        }

        private static void CheckSameSummarySiteProgress(object host, FieldChat chat, Rectangle pool)
        {
            var moved = pool;
            moved.Offset(-15, 0);
            var cells = new List<(Tile From, Tile To, byte Original, byte Other, int OtherType)>();
            for (int y = pool.Top; y < pool.Bottom; y++)
                for (int x = pool.Left; x < pool.Right; x++)
                {
                    var from = Main.tile[x, y];
                    var to = Main.tile[x - 15, y];
                    cells.Add((from, to, from.liquid, to.liquid, to.liquidType()));
                }
            var memory = Get(host, "SharedWorldMemory");
            var dirty = Rectangle.Union(pool, moved);
            var before = chat.Current?.TaskId;
            // Four actionable requests and one text close: batch the goal and
            // first observation, then repeat, refresh, and admit actual work.
            chat.SetTurnLimit(5);
            try
            {
                const string raw = "你去半径20格内的微光等我";
                var goal = Goal("commission", "微光", raw, "stay", "等我", "shimmer");
                goal.Arguments["radius"] = 20;
                var results = chat.Send(raw, new[] { goal, Sites(), Sites(), Sites(), Start() }, borrowSite: true,
                    changeScene: () =>
                    {
                        foreach (var cell in cells)
                        {
                            cell.From.liquid = 0;
                            cell.To.liquidType(3);
                            cell.To.liquid = cell.Original;
                        }
                        Call(memory, "Mark", dirty, true);
                    }, changeAfterSite: 2);
                Require(results[2].Repeated && results[1].Output == results[2].Output && !results[3].Repeated &&
                    results[3].EvidenceChanged && results[3].Output != results[1].Output &&
                    results[3].RecoveryFact == results[1].RecoveryFact && Enumerable.Range(pool.X, pool.Width)
                        .Any(x => results[1].Output.Contains("(" + x + ",")) && Enumerable.Range(moved.X, moved.Width)
                        .Any(x => results[3].Output.Contains("(" + x + ",")) && !results[4].IsError && chat.QueryReceipts == 2 &&
                    chat.Current?.TaskId != before && chat.Current.State == "accepted",
                    "same-summary changed site evidence breaks the no-progress streak and admits the newly observed pool: " +
                    String.Join(" | ", results.Skip(1).Select(result => result.Repeated + " " + result.Output)));
                Console.WriteLine("PASS same player message: unchanged lookup stalls once, same-shape pool moves, fresh private evidence permits native admission without a duplicate public site card.");
            }
            finally
            {
                chat.ClearTask();
                foreach (var cell in cells)
                {
                    cell.From.liquid = cell.Original;
                    cell.To.liquid = cell.Other;
                    cell.To.liquidType(cell.OtherType);
                }
                Call(memory, "Mark", dirty, true);
                chat.SetTurnLimit(4);
            }
        }

        internal static void CheckMissingBait(object host, Player body, Action step)
        {
            using (var chat = new FieldChat(host, body, step))
            {
                var origin = body.Bottom;
                chat.Commission(FishExact, Goal("commission", "最近的沙漠水池", FishExact, "fish", "钓鱼", "water", "沙漠"), "晶塔");
                var blocked = chat.Finish(6);
                var stoppedFeet = body.Bottom;
                Require(blocked.State == "failed" && blocked.Detail.Contains("鱼饵") && chat.ActionReceipt("鱼饵") &&
                    Vector2.DistanceSquared(origin, stoppedFeet) < 16 * 16,
                    "the screenshot fishing sentence gets a genuine native missing-bait receipt without leaving: " + Details(blocked) +
                    " at " + origin + " -> " + stoppedFeet + " / " + chat.Transcript());

                var why = chat.Send("为什么不去？遇到什么问题了？",
                    new[] { Tool("interpret_goal", ("intent", "status")), Start() });
                Require(why[0].Output.Contains("鱼饵") && why[1].IsError && chat.Current.TaskId == blocked.TaskId,
                    "the follow-up reports the same failed task and does not renew its authorization");
                chat.Send("你好", Array.Empty<ScriptedTool>());
                Require(chat.Current.TaskId == blocked.TaskId && body.Bottom == stoppedFeet && GetOptional(chat.Actor, "Fishing") == null,
                    "a greeting does not resume the previous job");
                Console.WriteLine("PASS normal SendChat -> missing bait and same-task why receipt: " + why[0].Output);
            }
        }

        internal static void CheckDesert(object host, Player body, Action step)
        {
            CheckCoastAdmission(host, body, step);
            CheckCoastBackground(host, body, step);
            CheckDesertProtocol(host, body, step);
            using (var chat = new FieldChat(host, body, step))
            {
                const string heldOut = "找离我近、还有水的沙地岸边，先替我把竿支起来。";
                Vector2 origin = body.Bottom;
                chat.Commission(heldOut, Goal("commission", "还有水的沙地岸边", heldOut, "fish", "把竿支起来", "water", "沙漠", "here"), "水");
                var result = chat.Finish(2800);
                var fishing = GetOptional(chat.Actor, "Fishing");
                Require(result.State == "succeeded" && fishing != null && (bool)Get(fishing, "CastConfirmed") &&
                    Vector2.DistanceSquared(origin, body.Bottom) >= 16 * 16 && body.ZoneDesert && body.Center.X / 16f > 227 &&
                    Main.projectile.Any(p => p.active && p.bobber && p.owner == body.whoAmI && p.wet) &&
                    chat.ActionReceipt("浮漂已进入核实后的水域"),
                    "normal chat reaches the actual eligible desert pool and casts an original wet float: " + result.State + " / " + result.Detail);
                for (int i = 0; i < 16; i++) step();
                Require(ReferenceEquals(fishing, GetOptional(chat.Actor, "Fishing")), "the real fishing activity continues after the finite chat receipt");
                Console.WriteLine("PASS normal SendChat -> persistent desert fishing: " + heldOut + " / " + result.Detail);
            }
        }

        private static void CheckCoastAdmission(object host, Player body, Action step)
        {
            const string raw = "你在右海岸钓鱼";
            using (var chat = new FieldChat(host, body, step))
            {
                chat.Replay("你好", (_, __, ___) => new LlmTurn("你好。", Array.Empty<LlmToolCall>(), "{}"), streamedDraft: "普通对话正在流式回复。");
                var existing = chat.TaskIds();
                chat.Replay(raw, (_, request, round) =>
                {
                    if (round == 1) return NativeCompanionContinuityChecks.ProtocolReply(null,
                        Wire("old-one", Execute("fish_at", ("destination", "right_ocean"), ("quantity", 1))),
                        Wire("old-two", Execute("fish_at", ("destination", "right_ocean"), ("quantity", 2))),
                        Wire("real-goal", Goal("commission", "右海岸", raw, "fish", "钓鱼")), Wire("only-admission", Start()),
                        Wire("late-old", Execute("fish_at", ("destination", "right_ocean"), ("quantity", 2))));
                    var results = request.Messages.Last(message => message.Kind == LlmMessageKind.ToolResults).Results;
                    Require(results[0].IsError && results[1].IsError && !results[2].IsError && !results[3].IsError &&
                        results[4].Repeated && results[4].Output == results[3].Output,
                        "different planner quantities cannot open two legacy jobs and subsequent requests read the same admitted receipt");
                    return new LlmTurn("收到。", Array.Empty<LlmToolCall>(), "{}");
                });
                var job = GetOptional(chat.Actor, "TaskWork");
                var fishing = ((IEnumerable)Get(job, "Steps")).Cast<CompanionTaskStep>().Single();
                Require(chat.TaskIds().Count(id => !existing.Contains(id)) == 1 && fishing.Operation == "fish_at" &&
                    Equals(fishing.Arguments["destination"], "right_ocean") && Equals(fishing.Arguments["quantity"], 0),
                    "the raw coast and uncounted continuing activity own the only native fishing task");
                Console.WriteLine("PASS v2 onsite admission gate: two mismatched legacy fish quantities rejected, same right-coast native task receipt and quota=0.");
                chat.ClearTask();

                existing = chat.TaskIds();
                foreach (string cue in new[] { "钓两条任务鱼", "钓几条任务鱼" })
                {
                    string rawQuest = "你去右海岸" + cue;
                    var refused = chat.Send(rawQuest, new[]
                    {
                        Goal("commission", "右海岸", rawQuest, "fish", cue),
                        Execute("fish_at", ("destination", "right_ocean"), ("quest_fish", true), ("quantity", 1))
                    });
                    Require(refused.All(result => result.IsError && result.Output.Contains("一条任务鱼")) && chat.TaskIds().SetEquals(existing),
                        "an excess or vague quest count cannot fall back to an ordinary casting job: " + rawQuest);
                }
                const string who = "在右海岸钓任务鱼的人是谁";
                var asked = chat.Send(who, new[]
                {
                    Goal("commission", "右海岸", who, "fish", "钓任务鱼"),
                    Execute("fish_at", ("destination", "right_ocean"), ("quest_fish", true))
                });
                Require(asked.All(result => result.IsError) && chat.TaskIds().SetEquals(existing),
                    "an unpunctuated identity question never commissions either fishing path");
                var allowed = chat.Send("右海岸有个渔夫，你去左海岸钓任务鱼", new[]
                {
                    Execute("fish_at", ("destination", "right_ocean"), ("quest_fish", true)),
                    Execute("fish_at", ("destination", "left_ocean"), ("quest_fish", true))
                });
                var quest = ((IEnumerable)Get(Get(chat.Actor, "TaskWork"), "Steps")).Cast<CompanionTaskStep>().Single();
                Require(allowed[0].IsError && !allowed[1].IsError && Equals(quest.Arguments["destination"], "left_ocean") &&
                    Equals(quest.Arguments["quest_fish"], true) && !quest.Arguments.ContainsKey("quantity"),
                    "only the coast of the quest-fish action is admitted and omitted quantity retains the native quest default of one");
                Console.WriteLine("PASS v2 quest fishing: excess and vague counts plus unpunctuated identity question rejected; actual coast accepted with native count default.");
            }
        }

        private static void CheckCoastBackground(object host, Player body, Action step)
        {
            const string raw = "右海岸有个渔夫，你去最近的水池钓鱼";
            var feet = body.Bottom;
            var velocity = body.velocity;
            using (var chat = new FieldChat(host, body, step))
            {
                chat.Commission(raw, Goal("commission", "水池", raw, "fish", "钓鱼", "water"), "水");
                var work = ((IEnumerable)Get(Get(chat.Actor, "TaskWork"), "Steps")).Cast<CompanionTaskStep>().Single();
                var result = chat.Finish(2800);
                var fishing = GetOptional(chat.Actor, "Fishing");
                Require(work.Operation == "investigate_site" && !work.Arguments.ContainsKey("destination") &&
                    result.State == "succeeded" && fishing != null && (bool)Get(fishing, "CastConfirmed") &&
                    Main.projectile.Any(p => p.active && p.bobber && p.owner == body.whoAmI && p.wet),
                    "a background coast does not redirect the validated nearby water task: " + Details(result));
                Console.WriteLine("PASS v2 coastal scope: background fisherman left the actual nearby pool route and original wet cast intact.");
            }
            body.Bottom = feet;
            body.velocity = velocity;
            Call(Get(Call(host, "Owned", body), "Behavior"), "PositionChanged", body);
        }

        private static void CheckDesertProtocol(object host, Player body, Action step)
        {
            var origin = body.Bottom;
            var velocity = body.velocity;
            using (var chat = new FieldChat(host, body, step))
            {
                var existing = chat.TaskIds();
                const string correction = "上次工具格式无效。这次请用接口的结构化工具字段。";
                string encodedTools = null;
                var requests = chat.Replay(FishExact, (connection, request, round) =>
                {
                    if (round == 1)
                    {
                        encodedTools = String.Join(",", EncodedToolNames(connection, request));
                        Require(!request.TextOnly && encodedTools.Contains("interpret_goal") && encodedTools.Contains("find_game") &&
                            encodedTools.Contains("start_local_task"), "the ordinary first fishing request actually encodes the three structured tools: " + encodedTools);
                        return NativeCompanionContinuityChecks.ProtocolReply(null,
                            Wire("wrong-owner", Execute("move_to", ("destination", "owner"))),
                            Wire("wrong-bed", Execute("move_to", ("destination", "bed"))),
                            Wire("wrong-arrive", Goal("commission", "沙漠水池", FishExact, "arrive", "去", "water", "沙漠")),
                            Wire("before-grounding", Start()));
                    }
                    if (round == 2)
                    {
                        Require(new[] { "wrong-owner", "wrong-bed", "wrong-arrive", "before-grounding" }.All(id => Result(request, id).IsError),
                            "a legacy owner or bed move, downgraded arrival or empty start cannot use the fishing action as authority");
                        return NativeCompanionContinuityChecks.Malformed();
                    }
                    if (round == 3)
                    {
                        Require(!request.TextOnly && request.Instructions.Contains(correction) && !request.Messages.Any(message =>
                            message.Turn?.SuppressedToolMarkup == true) && String.Join(",", EncodedToolNames(connection, request)) == encodedTools,
                            "the one corrective request retains usable encoded tools and omits the invalid body from prior wire");
                        // Only interpret the words on the wire in the corrective
                        // response. Neither query nor admission receives a fixed
                        // world location or precomputed proof from this fixture.
                        string raw = request.PlayerText;
                        string cue = raw.Substring(raw.Length - 2);
                        string subject = raw.Substring(2, raw.Length - cue.Length - 2);
                        return NativeCompanionContinuityChecks.ProtocolReply(null,
                            Wire("corrected-intent", Goal("commission", subject, raw, "fish", cue, "water", "沙漠")),
                            Wire("live-sites", Sites()), Wire("actual-admission", Start()));
                    }
                    Require(round == 4 && !Result(request, "actual-admission").IsError &&
                        Result(request, "live-sites").Output.Contains("水"), "current world yielded the site and issued a native admission before reply broke again");
                    return NativeCompanionContinuityChecks.Malformed();
                }, streamedDraft: "我已经下竿，正在收鱼。", hideDraft: true);
                var accepted = chat.Current;
                Require(requests.Count == 4 && requests.Count(request => request.Instructions.Contains(correction)) == 1 && accepted?.State == "accepted" &&
                    chat.TaskIds().Count(id => !existing.Contains(id)) == 1 && chat.Transcript().Contains("已接单") && !chat.Transcript().Contains("DSML"),
                    "body faults before and after admission produce exactly one correction and one native task: " + chat.Transcript());
                var result = chat.Finish(2800);
                var activity = GetOptional(chat.Actor, "Fishing");
                Require(result?.State == "succeeded" && result.TaskId == accepted.TaskId && activity != null && (bool)Get(activity, "CastConfirmed") &&
                    Vector2.DistanceSquared(origin, body.Bottom) >= 16 * 16 && body.ZoneDesert &&
                    Main.projectile.Any(projectile => projectile.active && projectile.bobber && projectile.owner == body.whoAmI && projectile.wet) &&
                    chat.ActionReceipt("浮漂已进入核实后的水域") && chat.TaskIds().Count(id => !existing.Contains(id)) == 1,
                    "the actual same one native fishing task walks, confirms biome, and owns a real wet float: " + Details(result) + " / " + chat.Transcript());
                Console.WriteLine("PASS v2 exact SendChat: tools encoded=" + encodedTools + ", one structural recovery before admission, no repeated work after malformed body, actual wet float: " + Details(result));
            }
            body.Bottom = origin;
            body.velocity = velocity;
            Call(Get(Call(host, "Owned", body), "Behavior"), "PositionChanged", body);

            LlmToolResult Result(LlmRequest request, string id) => request.Messages.Where(message => message.Kind == LlmMessageKind.ToolResults)
                .SelectMany(message => message.Results).Last(result => result.Id == id);
        }

        private static IEnumerable<string> EncodedToolNames(LlmConnectionSnapshot connection, LlmRequest request)
        {
            var infrastructure = typeof(JueMingR.Infrastructure.Llm.LlmHttpTransport).Assembly;
            var protocol = Activator.CreateInstance(infrastructure.GetType("JueMingR.Infrastructure.Llm.ChatCompletionsProtocol", true), new object[] { false });
            var body = (IDictionary)Call(protocol, "Encode", connection, connection.CopySettings(), request);
            return ((IEnumerable)body["tools"]).Cast<IDictionary>().Select(tool => (string)((IDictionary)tool["function"])["name"]);
        }

        private static LlmToolCall Wire(string id, ScriptedTool call) => new LlmToolCall(id, call.Name, "{}", call.Arguments);

        private static ScriptedTool Goal(string intent, string subject, string evidence = null, string action = null, string cue = null,
            string liquid = null, string biome = null, string relative = null) => Tool("interpret_goal", ("intent", intent),
            ("subject", subject), ("evidence", evidence), ("action", action), ("action_evidence", cue),
            ("liquid", liquid), ("biome", biome), ("relative_to", relative));
        private static ScriptedTool Sites() => Tool("find_game", ("kind", "sites"));
        private static ScriptedTool Start() => Tool("start_local_task");
        private static ScriptedTool Execute(string operation, params (string Key, object Value)[] args) => new ScriptedTool
        {
            Name = "start_local_task", Arguments = new Dictionary<string, object>
            {
                ["operation"] = "execute_operation", ["arguments"] = new Dictionary<string, object>
                {
                    ["operation"] = operation, ["title"] = "旧任务请求", ["arguments"] = args.ToDictionary(arg => arg.Key, arg => arg.Value)
                }
            }
        };
        private static string Details(CompanionTaskSnapshot task) => task.Detail + " " +
            String.Join(" | ", task.Attempts.Select(attempt => attempt.Detail));
        private static ScriptedTool Tool(string name, params (string Key, string Value)[] fields) =>
            new ScriptedTool { Name = name, Arguments = fields.Where(field => field.Value != null)
                .ToDictionary(field => field.Key, field => (object)field.Value) };

        private sealed class ScriptedTool
        {
            internal string Name;
            internal Dictionary<string, object> Arguments;
        }

        private sealed class FieldChat : IDisposable
        {
            // Replay model interpretations while leaving SendChat, the game
            // query, task admission and original actor updates in production.
            private readonly object host;
            private readonly CompanionProfile profile;
            private readonly Action step;
            private readonly (NativeCompanionChatChecks.Transport Remote, NativeCompanionChatChecks.Store Store, Action Restore) fixture;
            private readonly IDictionary sessions;
            private readonly object sessionKey, previousSession;
            internal object Actor { get; }

            internal FieldChat(object host, Player body, Action step)
            {
                this.host = host;
                this.step = step;
                Actor = Call(host, "Owned", body);
                profile = (CompanionProfile)Get(Actor, "Profile");
                // Give the scripted store a fresh session so it never saves to a
                // history writer retained by an earlier native scenario.
                sessions = (IDictionary)Get(host, "chats");
                sessionKey = (profile.OwnerId, profile.Id);
                previousSession = sessions[sessionKey];
                sessions.Remove(sessionKey);
                fixture = NativeCompanionChatChecks.Attach(host);
            }

            private object View() => Call(host, "GetChat", profile.OwnerId, profile.Id);
            internal CompanionTaskSnapshot Current => (CompanionTaskSnapshot)Call(host, "GetTask", profile.OwnerId, profile.Id, null);
            internal HashSet<Guid> TaskIds() => new HashSet<Guid>(((IDictionary)Get(host, "taskLedger")).Keys.Cast<Guid>());
            internal bool ActionReceipt(string fact) => Receipt("action", fact);
            internal int QueryReceipts => LatestEntries().Count(entry => entry.Kind == "query");
            internal void SetTurnLimit(int limit)
            {
                var connections = (LlmConnections)Get(host, "ChatConnections");
                var draft = connections.Edit(connections.DefaultId);
                draft.MaxModelTurns = limit;
                connections.SaveAsync(draft).GetAwaiter().GetResult();
            }
            private IEnumerable<LlmHistoryEntry> LatestEntries() => ((IReadOnlyList<LlmHistoryEntry>)Get(View(), "Entries"))
                .Reverse().TakeWhile(entry => entry.Kind != "user");
            private bool Receipt(string kind, string fact) => LatestEntries().Any(entry => entry.Kind == kind && entry.Text.Contains(fact));
            internal string Transcript() => String.Join(" | ", LatestEntries().Reverse().Select(entry => entry.Kind + ": " + entry.Text));
            private void PumpUntil(Func<bool> check) => NativeQuickItemChecks.Until(() => { Call(host, "PumpChat"); return check(); });

            internal IReadOnlyList<LlmRequest> Replay(string raw, Func<LlmConnectionSnapshot, LlmRequest, int, LlmTurn> next,
                string streamedDraft = null, bool hideDraft = false)
            {
                PumpUntil(() => (bool)Get(View(), "CanSend"));
                var connections = (LlmConnections)Get(host, "ChatConnections");
                Require(connections.TryResolve(profile.OwnerId, profile.Id, out var connection, out _), "the isolated replay owns a connection snapshot");
                var requests = new List<LlmRequest>();
                Exception fault = null;
                fixture.Remote.Reply = request =>
                {
                    requests.Add(request);
                    try { return Task.FromResult(next(connection, request, requests.Count)); }
                    catch (Exception error) { fault = error; throw; }
                };
                var stream = streamedDraft == null ? null : new FirstExchangeDraft(fixture.Remote, streamedDraft);
                if (stream != null) Set(host, "chatTransport", stream);
                try
                {
                    var args = new object[] { profile.OwnerId, profile.Id, raw, null };
                    Require((bool)Call(host, "SendChat", args), "ordinary send admitted the raw fishing request: " + args[3]);
                    if (stream != null)
                    {
                        PumpUntil(() => stream.Published.Task.IsCompleted);
                        Require((string)Get(View(), "DraftReply") == (hideDraft ? "" : streamedDraft),
                            "current public chat view preserves ordinary streaming and excludes made-up field action previews");
                        stream.Continue.TrySetResult(true);
                    }
                    PumpUntil(() => !(bool)Get(View(), "IsRunning"));
                }
                finally
                {
                    if (stream != null)
                    {
                        stream.Continue.TrySetResult(true);
                        Set(host, "chatTransport", fixture.Remote);
                    }
                }
                if (fault != null) throw new InvalidOperationException("The synthetic model exchange stopped in round " + requests.Count, fault);
                Require(requests.Count > 0 && requests.All(request => request.PlayerText == raw), "every attempted request keeps the actual raw player words");
                return requests;
            }

            private sealed class FirstExchangeDraft : ILlmTransport
            {
                private readonly ILlmTransport inner;
                private readonly string draft;
                private int count;
                internal readonly TaskCompletionSource<bool> Published = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                internal readonly TaskCompletionSource<bool> Continue = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                internal FirstExchangeDraft(ILlmTransport inner, string draft) { this.inner = inner; this.draft = draft; }

                public async Task<LlmTurn> CompleteAsync(LlmConnectionSnapshot connection, LlmRequest request, Action<string> onText,
                    CancellationToken cancellation)
                {
                    if (Interlocked.Increment(ref count) == 1)
                    {
                        onText(draft);
                        Published.TrySetResult(true);
                        await Continue.Task.ConfigureAwait(false);
                    }
                    return await inner.CompleteAsync(connection, request, onText, cancellation).ConfigureAwait(false);
                }

                public Task<IReadOnlyList<LlmModelInfo>> DiscoverAsync(LlmConnectionSnapshot connection, CancellationToken cancellation) =>
                    inner.DiscoverAsync(connection, cancellation);
            }

            internal LlmToolResult[] Send(string raw, ScriptedTool[] calls, bool borrowSite = false, Action changeScene = null, int changeAfterSite = 1)
            {
                int sent = 0, waitingForScene = 0;
                bool advertised = true;
                var results = new List<LlmToolResult>();
                var requests = new List<LlmRequest>();
                var sceneReady = changeScene == null ? null : new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.Remote.Reply = async request =>
                {
                    requests.Add(request);
                    if (sent > 0)
                        results.AddRange(request.Messages.LastOrDefault(message => message.Kind == LlmMessageKind.ToolResults)?.Results ??
                            Array.Empty<LlmToolResult>());
                    if (sent == calls.Length) return new LlmTurn("我看到了游戏回执。", Array.Empty<LlmToolCall>(), "{}");
                    if (sceneReady != null && requests.Count == changeAfterSite + 1)
                    {
                        // A tool result has reached the model. Apply the world
                        // change on the original fixture thread before the
                        // next lookup in this same player message.
                        Volatile.Write(ref waitingForScene, 1);
                        await sceneReady.Task.ConfigureAwait(false);
                    }
                    int end = sent + (sceneReady != null && sent == 0 ? 2 : 1);
                    var proposals = new List<LlmToolCall>();
                    for (; sent < end; sent++)
                    {
                        var tool = calls[sent];
                        advertised &= !request.TextOnly && request.Tools.Any(available => available.Name == tool.Name);
                        var fields = new Dictionary<string, object>(tool.Arguments);
                        // Only reuse a reference supplied by this live site's result.
                        const string prefix = "地点凭据：";
                        var site = borrowSite && tool.Name == "start_local_task"
                            ? results.LastOrDefault()?.Output.Split('\n').LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) : null;
                        if (site != null) fields["site"] = site.Substring(prefix.Length);
                        proposals.Add(new LlmToolCall("field-" + (sent + 1), tool.Name, "{}", fields));
                    }
                    return new LlmTurn("", proposals, "{}");
                };
                PumpUntil(() => (bool)Get(View(), "CanSend"));
                var args = new object[] { profile.OwnerId, profile.Id, raw, null };
                Require((bool)Call(host, "SendChat", args), "normal SendChat accepted field message: " + args[3]);
                PumpUntil(() =>
                {
                    if (sceneReady != null && Interlocked.Exchange(ref waitingForScene, 0) == 1)
                    {
                        try { changeScene(); }
                        finally { sceneReady.TrySetResult(true); }
                    }
                    return !(bool)Get(View(), "IsRunning");
                });
                Require(requests.Count == calls.Length + (sceneReady == null ? 1 : 0) && advertised && requests.All(request => request.PlayerText == raw) &&
                    (calls.Length > 0 || requests[0].Tools.Count == 0) && results.Count == calls.Length && results.All(result => result != null),
                    "normal chat round trip kept original words and advertised current registered tools: " + raw + " / " + Get(View(), "Status"));
                return results.ToArray();
            }

            internal void Commission(string raw, ScriptedTool goal, string expectedObservation)
            {
                var before = Current?.TaskId;
                var results = Send(raw, new[] { goal, Sites(), Start() }, borrowSite: true);
                Require(results.All(result => !result.IsError) && results[1].Output.Contains(expectedObservation) &&
                    Current != null && Current.TaskId != before && Current.State == "accepted" && Receipt("query", "已接单"),
                    "structured goal and actual site observation lead to a new native task: " + raw + " / " +
                    String.Join(" | ", results.Select(result => result.Output)));
            }

            internal CompanionTaskSnapshot Finish(int frames)
            {
                for (int i = 0; i < frames && Current.IsActive; i++) step();
                return Current;
            }

            internal void ClearTask() => Call(host, "StopTask", profile.OwnerId, profile.Id, null);

            public void Dispose()
            {
                Call(host, "StopChatReply", profile.OwnerId, profile.Id);
                ClearTask();
                Call(host, "PumpChat");
                sessions.Remove(sessionKey);
                if (previousSession != null) sessions.Add(sessionKey, previousSession);
                fixture.Restore();
            }
        }
    }
}
