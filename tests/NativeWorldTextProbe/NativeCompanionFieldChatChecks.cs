using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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

        internal static void CheckShimmer(object host, Player body, Action step)
        {
            using (var chat = new FieldChat(host, body, step))
            {
                const string heldOut = "我随后过去，你先在那汪发紫光的水边歇一会儿。";
                var origin = body.Bottom;
                var velocity = body.velocity;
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

        private static ScriptedTool Goal(string intent, string subject, string evidence = null, string action = null, string cue = null,
            string liquid = null, string biome = null, string relative = null) => Tool("interpret_goal", ("intent", intent),
            ("subject", subject), ("evidence", evidence), ("action", action), ("action_evidence", cue),
            ("liquid", liquid), ("biome", biome), ("relative_to", relative));
        private static ScriptedTool Sites() => Tool("find_game", ("kind", "sites"));
        private static ScriptedTool Start() => Tool("start_local_task");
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
            internal bool ActionReceipt(string fact) => Receipt("action", fact);
            private IEnumerable<LlmHistoryEntry> LatestEntries() => ((IReadOnlyList<LlmHistoryEntry>)Get(View(), "Entries"))
                .Reverse().TakeWhile(entry => entry.Kind != "user");
            private bool Receipt(string kind, string fact) => LatestEntries().Any(entry => entry.Kind == kind && entry.Text.Contains(fact));
            internal string Transcript() => String.Join(" | ", LatestEntries().Reverse().Select(entry => entry.Kind + ": " + entry.Text));
            private void PumpUntil(Func<bool> check) => NativeQuickItemChecks.Until(() => { Call(host, "PumpChat"); return check(); });

            internal LlmToolResult[] Send(string raw, ScriptedTool[] calls, bool borrowSite = false)
            {
                int round = 0;
                var results = new List<LlmToolResult>();
                var requests = new List<LlmRequest>();
                fixture.Remote.Reply = request =>
                {
                    requests.Add(request);
                    if (round++ > 0 && calls.Length > 0)
                        results.Add(request.Messages.LastOrDefault(message => message.Kind == LlmMessageKind.ToolResults)?.Results.Single());
                    if (round > calls.Length)
                        return Task.FromResult(new LlmTurn("我看到了游戏回执。", Array.Empty<LlmToolCall>(), "{}"));

                    var tool = calls[round - 1];
                    var fields = new Dictionary<string, object>(tool.Arguments);
                    // Only reuse a reference supplied by this live site's result.
                    const string prefix = "地点凭据：";
                    var site = borrowSite && tool.Name == "start_local_task"
                        ? results.LastOrDefault()?.Output.Split('\n').LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) : null;
                    if (site != null) fields["site"] = site.Substring(prefix.Length);
                    return Task.FromResult(new LlmTurn("", new[] { new LlmToolCall("field-" + round, tool.Name, "{}", fields) }, "{}"));
                };
                PumpUntil(() => (bool)Get(View(), "CanSend"));
                var args = new object[] { profile.OwnerId, profile.Id, raw, null };
                Require((bool)Call(host, "SendChat", args), "normal SendChat accepted field message: " + args[3]);
                PumpUntil(() => !(bool)Get(View(), "IsRunning"));
                Require(requests.Count == calls.Length + 1 && requests.All(request => request.PlayerText == raw) &&
                    requests.Take(calls.Length).Select((request, index) => request.Tools.Any(tool => tool.Name == calls[index].Name)).All(found => found) &&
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
