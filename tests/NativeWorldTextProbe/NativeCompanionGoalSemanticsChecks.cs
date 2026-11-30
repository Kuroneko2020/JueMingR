using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using JueMingR.Features.Llm;
using JueMingR.Infrastructure.Llm;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Llm;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.NetModules;
using Terraria.ID;
using Terraria.Net;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCompanionGoalSemanticsChecks
    {
        internal static void Run(object context)
        {
            PrepareWorld();
            var host = Get(context, "Companions");
            var archive = Get(host, "profiles");
            NativeQuickItemChecks.Until(() => { Call(context, "UpdateRuntime"); return (bool)Get(archive, "Ready"); });
            const int source = 46, exit = 65, floor = 73, pylonRow = floor - 4, pool = 82;
            Main.maxTilesX = Main.maxTilesY = 160;
            Main.rightWorld = Main.bottomWorld = 160 * 16;
            Main.Map = new Terraria.Map.WorldMap(160, 160);
            Main.PylonSystem = new TeleportPylonsSystem();
            Main.worldSurface = pylonRow - 12;
            if (NetManager.Instance.GetModule<NetTeleportPylonModule>() == null) NetManager.Instance.Register<NetTeleportPylonModule>();
            var player = Main.LocalPlayer;
            using (var scene = new NativeCompanionVerticalFollowChecks.Scenario(host, archive, player, "改法验证",
                source * 16 + 8, floor, () =>
                {
                    for (int x = 40; x <= 104; x++) NativeToolsChecks.Tile(x, floor, TileID.Stone);
                    for (int x = pool; x < pool + 5; x++)
                        for (int y = floor - 3; y < floor; y++)
                        {
                            Main.tile[x, y].liquid = 255;
                            Main.tile[x, y].liquidType(3);
                        }
                }))
            {
                var profile = (CompanionProfile)Get(scene.Actor, "Profile");
                Guid profileId = profile.Id;
                var presets = LlmPresetCatalog.Load();
                var preset = presets.Single(row => row.Id == "deepseek_official_chat");
                var options = new LlmConnectionSettings
                {
                    PresetId = preset.Id, Protocol = preset.Protocol, BaseUrl = preset.BaseUrl, InferencePath = preset.InferencePath,
                    AuthMode = preset.AuthMode, DisplayName = "本地协议夹具", Model = "fixture-model",
                    CredentialKind = preset.CredentialKinds[0],
                    Stream = false, GameActionsEnabled = true, InputBudget = 22000, MaxModelTurns = 12, MaxToolCalls = 18
                };
                var connectionId = Guid.NewGuid();
                var secretVersion = Guid.NewGuid();
                var store = new NativeCompanionChatChecks.Store
                    { Configuration = new LlmStoredConfiguration { Enabled = true, DefaultId = connectionId } };
                store.Configuration.Secrets.Add(secretVersion, new LlmConnectionSecrets("isolated-fixture-token", "", ""));
                store.Configuration.Connections.Add(connectionId, new LlmStoredConnection(connectionId, options, secretVersion));
                var response = new Queue<Func<string, string>>();
                using (var transport = new LlmHttpTransport(_ => new LocalResponse(body =>
                {
                    lock (response) return response.Dequeue()(body);
                })))
                {
                    Call(host, "ConfigureChat", new LlmConnections(presets, store, transport), transport, store);
                    object View() => Call(host, "GetChat", profile.OwnerId, profileId);
                    void PumpUntil(Func<bool> check) => NativeQuickItemChecks.Until(() => { Call(host, "PumpChat"); return check(); });
                    void Send(string text, params Func<string, string>[] provider)
                    {
                        lock (response) foreach (var step in provider) response.Enqueue(step);
                        var send = new object[] { profile.OwnerId, profileId, text, null };
                        Require((bool)Call(host, "SendChat", send), "production chat accepts " + text + " " + send[3]);
                        PumpUntil(() => !(bool)Get(View(), "IsRunning"));
                        lock (response) Require(response.Count == 0, "production request consumed all expected exchanges: " + text);
                    }
                    CompanionTaskSnapshot TaskView() => (CompanionTaskSnapshot)GetOptional(View(), "Task");
                    PumpUntil(() => (bool)Get(View(), "CanSend"));

                    const string weather = "天气真好";
                    Send(weather,
                        body =>
                        {
                            Require(body.Contains("\"name\":\"interpret_player_request\"") && !body.Contains("\"name\":\"start_local_task\""),
                                "semantic transport has no action tool");
                            return Turn(Use("read", "interpret_player_request", Fields(("act", "read"))),
                                Use("same-group", "start_local_task", Fields(("operation", "stand_by"))));
                        },
                        body => Turn(Use("false-declaration", "interpret_goal", Fields(("intent", "plan"), ("subject", weather), ("evidence", weather),
                            ("requirements", new[] { Fields(("id", "fake"), ("steps", new[] { Fields(("operation", "stand_by")) })) })))),
                        body =>
                        {
                            Require(body.Contains("player_semantics"), "false plan rejected by the sealed read interpretation");
                            return Text("今天天气不错。");
                        });
                    Require(TaskView() == null, "unrequested native stand-by never entered the ledger");
                    var honest = (LlmChatProgress)Get(View(), "Progress");
                    Require(honest.Exchanges[0].Completion.StructuredCalls == 2 && honest.Exchanges[0].Dispatched == 1 &&
                        honest.Exchanges[1].Refused == 1 && !honest.Exchanges.Any(exchange => exchange.HostAdmitted),
                        "production diagnostics distinguish structured calls, refused host plans, and task admission");

                    const string commission = "去微光等我";
                    Send(commission,
                        body => Turn(Use("commission-meaning", "interpret_player_request", Fields(("act", "commission"), ("evidence", commission),
                            ("effects", new[] { Fields(("effect", "stand_by"), ("scope", Fields(("liquid", "shimmer")))) })))),
                        body => Turn(Use("commission-plan", "interpret_goal", Fields(("intent", "commission"), ("subject", "微光"),
                            ("action", "stay"), ("liquid", "shimmer"), ("commit", true)))),
                        body => Text("已受理去微光等待。"));
                    var admitted = TaskView();
                    Require(admitted != null && admitted.GoalId != Guid.Empty && admitted.TaskId != Guid.Empty,
                        "native task ledger accepted an actual scoped commissioning action");

                    var ledger = (System.Collections.IDictionary)Get(host, "taskLedger");
                    var job = ledger[admitted.TaskId];
                    var navigation = Get(Get(scene.Actor, "Behavior"), "Navigator");
                    for (int i = 0; i < 3; i++) scene.StepOwner(Vector2.Zero);
                    Require(Get(job, "TravelMethod").ToString() == "Automatic" && !(bool)Get(navigation, "PylonConfirmed"),
                        "ongoing original route begins in automatic mode before the player asks for a mandatory pylon");
                    NativeCompanionFacilityFollowChecks.PlacePylon(source, pylonRow, TeleportPylonType.Victory);
                    NativeCompanionFacilityFollowChecks.PlacePylon(exit, pylonRow, TeleportPylonType.Underground);
                    Main.npc[0] = NativeCompanionFacilityFollowChecks.PylonResident(NPCID.Guide, 0, exit + 3, floor);
                    Main.npc[1] = NativeCompanionFacilityFollowChecks.PylonResident(NPCID.Merchant, 1, exit + 4, floor);
                    const string change = "你在干什么？直接用晶塔啊";
                    Send(change,
                        body => Turn(Use("revise-meaning", "interpret_player_request",
                            Fields(("act", "revise"), ("evidence", change), ("travel", "required_pylon")))),
                        body => Detail("details-move", "move_to"),
                        body => Detail("details-destination", "observe_destinations"),
                        body => Detail("details-recall", "recall_to_owner"),
                        body =>
                        {
                            Require(!body.Contains("\"tool_choice\":\"none\""), "distinct registry details leave action tools available");
                            return Turn(Use("read-status", "interpret_goal", Fields(("intent", "status"))),
                                Use("revise-route", "revise_goal_travel",
                                Fields(("goal_id", admitted.GoalId.ToString("N")), ("mode", "required_pylon"))));
                        },
                        body => Text("当前目标已改用晶塔，实际传送和抵达仍待核对。"));
                    var revised = TaskView();
                    Require(revised.GoalId == admitted.GoalId && revised.TaskId == admitted.TaskId &&
                        Get(job, "TravelMethod").ToString() == "RequirePylon", "compound status does not consume an accepted in-place method revision");
                    var progress = (LlmChatProgress)Get(View(), "Progress");
                    Require(progress.Exchanges.Any(exchange => exchange.Completion.StructuredCalls == 2 && exchange.LocalToolsEnabled &&
                        exchange.AdvertisedTools > 2 && !exchange.WireToolsDisabled && exchange.Dispatched == 2 && exchange.HostAdmitted),
                        "same process records the actual provider tool permission, endpoint and native admission separately");

                    var resident = scene.Body;
                    player.Bottom = new Vector2((source + 3) * 16 + 8, floor * 16);
                    resident.inventory[0] = new Item(ItemID.WormholePotion) { stack = 2 };
                    Vector2 oldPosition = resident.position;
                    const string recall = "先用虫洞药水传到我身边，再继续去微光。";
                    Send(recall,
                        input => Turn(Use("recall-meaning", "interpret_player_request", Fields(("act", "revise"), ("evidence", recall),
                            ("effects", new[] { Fields(("effect", "recall_to_owner")) })))),
                        input => Turn(Use("recall-transport", "recall_via_owner", Fields(("goal_id", admitted.GoalId.ToString("N"))))),
                        input => Text("传送已经按游戏回执结算。"));
                    var afterRecall = TaskView();
                    Require(afterRecall?.GoalId == admitted.GoalId && afterRecall.TaskId == admitted.TaskId &&
                        resident.inventory[0].stack == 1 && resident.position != oldPosition && Vector2.Distance(resident.Bottom, player.Bottom) <= 18f,
                        "one verified native wormhole debit and arrival remain associated with the same active goal and task");
                    Console.WriteLine("PASS production chat wire: sealed read, native commission, three distinct real details, compound status and same-goal required-pylon revision.");
                    Console.WriteLine("PASS same-goal native wormhole leg: one actual potion debit, owner vicinity arrival and original goal/task retained.");

                    int transfers = 0;
                    Vector2 actualExit = default;
                    for (int tick = 0; tick < 1000 && TaskView()?.IsActive == true; tick++)
                    {
                        Vector2 before = resident.Bottom;
                        scene.StepOwner(Vector2.Zero);
                        if ((bool)Get(navigation, "PylonConfirmed") && actualExit == default) actualExit = resident.Bottom;
                        if (Vector2.DistanceSquared(before, resident.Bottom) > 100 * 100) transfers++;
                    }
                    var arrived = TaskView();
                    Console.WriteLine($"CHAT PYLON transfers={transfers} exit={actualExit} shore={resident.Bottom} task={arrived?.State}/{arrived?.Detail}");
                    Require(arrived?.GoalId == admitted.GoalId && arrived.TaskId == admitted.TaskId && arrived.State == "succeeded" &&
                        transfers == 1 && Math.Abs(actualExit.X - (exit * 16 + 18)) <= 3f && resident.Bottom.X > actualExit.X + 72 &&
                        Math.Abs(resident.Center.X / 16 - pool) < 8 && !resident.wet &&
                        (bool)Get(Get(scene.Actor, "TaskTravel"), "Arrived"),
                        "same player-issued goal consumes the native pylon receipt, walks out, and settles into real dry Shimmer standby");
                    Vector2 stable = resident.Bottom;
                    for (int tick = 0; tick < 16; tick++) scene.StepOwner(Vector2.Zero);
                    Require(!resident.wet && Vector2.DistanceSquared(stable, resident.Bottom) < 16 * 16, "native standby remains on the dry Shimmer shore");
                    Console.WriteLine("PASS same-body complete chain from player chat through required native pylon, onward walk and original Shimmer standby.");
                }
            }
        }

        internal static void PrepareWorld()
        {
            NativeFishingChecks.InitializeNativeEnvironment();
            new Harmony("JueMingR.Tests.QuickItemOutlets").Unpatch(AccessTools.Method(typeof(Player), "Spawn"),
                HarmonyPatchType.Prefix, "JueMingR.Tests.QuickItemOutlets");
            Main.leftWorld = Main.topWorld = 0;
            Main.rightWorld = Main.maxTilesX * 16;
            Main.bottomWorld = Main.maxTilesY * 16;
            Main.spawnTileX = 40;
            Main.spawnTileY = 43;
            NativeCompanionCoreLifecycleChecks.PrepareHuman();
        }

        private static Dictionary<string, object> Fields(params (string Key, object Value)[] fields) =>
            fields.ToDictionary(pair => pair.Key, pair => pair.Value);

        private static string Detail(string id, string operation) => Turn(Use(id, "find_game", Fields(("kind", "details"), ("operation", operation))));

        private static object Use(string id, string name, object args) => Fields(("id", id), ("type", "function"),
            ("function", Fields(("name", name), ("arguments", Encode(args)))));

        private static string Turn(params object[] tools) => Encode(Fields(("choices", new[]
        {
            Fields(("finish_reason", "tool_calls"), ("message", Fields(("role", "assistant"), ("tool_calls", tools))))
        })));

        private static string Text(string text) => Encode(Fields(("choices", new[]
        {
            Fields(("finish_reason", "stop"), ("message", Fields(("role", "assistant"), ("content", text))))
        })));

        private static string Encode(object value) => (string)typeof(LlmHttpTransport).Assembly.GetType("JueMingR.Infrastructure.Llm.LlmJson")
            .GetMethod("Write").Invoke(null, new[] { value });

        private sealed class LocalResponse : HttpMessageHandler
        {
            private readonly Func<string, string> reply;
            internal LocalResponse(Func<string, string> reply) { this.reply = reply; }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
            {
                string body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(body), Encoding.UTF8, "application/json") };
            }
        }
    }
}
