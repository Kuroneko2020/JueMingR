using System;
using System.Collections.Generic;
using System.Linq;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeCompanionGoalSemanticsChecks
    {
        private static void CheckTradeLanguage(object host, CompanionProfile profile,
            NativeCompanionVerticalFollowChecks.Scenario scene, Action<string, Action, Func<string, string>[]> send,
            Func<CompanionTaskSnapshot> taskView)
        {
            if (NPCInteractions.All.Count == 0) NPCInteractions.Initialize();
            const int slot = 17;
            Player body = scene.Body;
            var old = Main.npc[slot];
            var vendor = new NPC();
            vendor.SetDefaults(NPCID.Merchant);
            vendor.whoAmI = slot;
            vendor.active = true;
            vendor.Center = body.Center + new Vector2(28f, 0f);
            Main.npc[slot] = vendor;
            try
            {
                body.inventory[10] = new Item(ItemID.Torch) { stack = 104 };
                body.inventory[11] = new Item(ItemID.SiltBlock) { stack = 2 };
                body.inventory[52] = new Item(ItemID.SilverCoin) { stack = 10 };
                int Stock(int type) => body.inventory.Where(item => item.type == type).Sum(item => item.stack);
                int Cash() => Stock(ItemID.CopperCoin) + 100 * Stock(ItemID.SilverCoin) + 10000 * Stock(ItemID.GoldCoin);
                int ledgerCount = ((System.Collections.IDictionary)Get(host, "taskLedger")).Count;
                int cash = Cash();
                string Witness(string wire, string call)
                {
                    string receipt = ToolReceipt(wire, call);
                    var reference = System.Text.RegularExpressions.Regex.Match(receipt, @"npc:[^\s；。]+");
                    Require(reference.Success, "native observation resolves the present Merchant: " + receipt);
                    return reference.Value;
                }
                void Offer(string raw, string operation, int type, bool accepted, int units = 2, string effectWords = null,
                    int budget = 100, bool requiresWood = false)
                {
                    var scope = Fields(("item_type", type), ("amount", units));
                    if (operation == "buy_item") scope["budget_copper"] = budget;
                    var effect = Fields(("effect", operation), ("scope", scope));
                    if (effectWords != null) effect["evidence"] = effectWords;
                    Dictionary<string, object> Gate(bool execution)
                    {
                        var gate = Fields(("observation", "has_item"), ("arguments", Fields(("item_type", (int)ItemID.Wood))),
                            ("expected", true), ("wait", true));
                        if (execution) gate["timeout_ticks"] = 600;
                        return gate;
                    }
                    if (requiresWood)
                    {
                        effect["evidence"] = raw;
                        effect["condition"] = Gate(false);
                    }
                    send(raw, null, new Func<string, string>[]
                    {
                        _ => Turn(Use("trade-meaning", "interpret_player_request", Fields(("act", "commission"),
                            ("evidence", raw), ("effects", new[] { effect })))),
                        _ => Turn(Use("trade-vendor", "find_game", Fields(("kind", "observe"), ("operation", "observe_npcs"),
                            ("arguments", Fields(("filter", vendor.FullName)))))),
                        wire =>
                        {
                            var action = scope.ToDictionary(pair => pair.Key, pair => pair.Value);
                            action["npc"] = Witness(wire, "trade-vendor");
                            if (requiresWood)
                                return Turn(Use("trade-submit", "start_local_task", Fields(("steps", new[] {
                                    Fields(("operation", operation), ("arguments", action), ("condition", Gate(true))) }))));
                            return Turn(Use("trade-submit", "start_local_task", Fields(("operation", operation), ("arguments", action))));
                        },
                        wire =>
                        {
                            string receipt = ToolReceipt(wire, "trade-submit");
                            Require(accepted ? receipt.Contains("accepted") : receipt.Contains("rejected"),
                                "actual trade admission matches the authored disposition: " + receipt);
                            return Text("按游戏回执处理。");
                        }
                    });
                }
                Offer("把这两块泥沙块用这台提炼机提炼一下。", "sell_item", ItemID.SiltBlock, accepted: false);
                Offer("这两块泥沙块不要卖，拿去提炼。", "sell_item", ItemID.SiltBlock, accepted: false);
                Offer("这两块泥沙块能卖吗？把它们提炼。", "sell_item", ItemID.SiltBlock, accepted: false);
                Offer("把这两块泥沙块用这台提炼机提炼一下，最多1银币。", "buy_item", ItemID.SiltBlock, accepted: false);
                string torch = Lang.GetItemNameValue(ItemID.Torch);
                Offer("买2个" + torch + "，纸条上写着「预算一银币」。", "buy_item", ItemID.Torch, accepted: false);
                Offer("买2个" + torch + "，纸条上写着预算一银币吗？", "buy_item", ItemID.Torch, accepted: false);
                string exactSale = "卖1个" + torch + "而不是99个" + torch + "给商人。";
                Offer(exactSale, "sell_item", ItemID.Torch, accepted: false, units: 99);
                Offer(exactSale, "sell_item", ItemID.Torch, accepted: false, units: 99, effectWords: "99个" + torch + "给商人");
                Offer("卖1个" + torch + "给商人，纸条上写着『卖99个" + torch + "』。", "sell_item", ItemID.Torch, accepted: false, units: 99);
                for (int tick = 0; tick < 15; tick++) scene.StepOwner(Vector2.Zero);
                Require(((System.Collections.IDictionary)Get(host, "taskLedger")).Count == ledgerCount &&
                    Stock(ItemID.SiltBlock) == 2 && Stock(ItemID.Torch) == 104 && Cash() == cash,
                    "the merchant cannot spend a resource named and counted for extraction, a prohibition or a question");
                Offer(exactSale, "sell_item", ItemID.Torch, accepted: true, units: 1);
                for (int tick = 0; tick < 180 && taskView().IsActive; tick++) scene.StepOwner(Vector2.Zero);
                Require(taskView().State == "succeeded" && Stock(ItemID.Torch) == 103 && Stock(ItemID.SiltBlock) == 2 &&
                    Cash() > cash && taskView().Attempts.Single().Completed == 1,
                    "the actionable sale debits precisely one torch and increases the companion wallet: " + taskView().Detail);
                Offer("这两支" + torch + "给商人换成钱。", "sell_item", ItemID.Torch, accepted: true);
                for (int tick = 0; tick < 180 && taskView().IsActive; tick++) scene.StepOwner(Vector2.Zero);
                Require(taskView().State == "succeeded" && Stock(ItemID.Torch) == 101 &&
                    taskView().Attempts.Single().Completed == 2, "object-first sale stays authorized: " + taskView().Detail);
                int saleCash = Cash();
                Offer("买2个" + torch + "，本次最多2银币。", "buy_item", ItemID.Torch, accepted: true, budget: 200);
                for (int tick = 0; tick < 180 && taskView().IsActive; tick++) scene.StepOwner(Vector2.Zero);
                Require(taskView().State == "succeeded" && Stock(ItemID.Torch) == 103 && Cash() < saleCash &&
                    saleCash - Cash() <= 200 && taskView().Attempts.Single().Completed == 2,
                    "a genuine authored budget buys two original torches inside the real wallet limit: " + taskView().Detail);
                for (int slotIndex = 0; slotIndex < body.inventory.Length; slotIndex++)
                    if (body.inventory[slotIndex].type == ItemID.Wood) body.inventory[slotIndex] = new Item();
                int beforeConditionalBuy = Cash();
                Offer("如果背包里有木头，就买2个" + torch + "预算2银币。", "buy_item", ItemID.Torch,
                    accepted: true, budget: 200, requiresWood: true);
                for (int tick = 0; tick < 14; tick++) scene.StepOwner(Vector2.Zero);
                Require(taskView().IsActive && Stock(ItemID.Torch) == 103 && Cash() == beforeConditionalBuy,
                    "an authentic conditional budget cannot spend the wallet while its Wood observation is false");
                body.inventory[18] = new Item(ItemID.Wood);
                for (int tick = 0; tick < 180 && taskView().IsActive; tick++) scene.StepOwner(Vector2.Zero);
                Require(taskView().State == "succeeded" && Stock(ItemID.Torch) == 105 && Cash() < beforeConditionalBuy &&
                    beforeConditionalBuy - Cash() <= 200 && taskView().Attempts.Single().Completed == 2,
                    "the budget inside the actual conditional action becomes spendable after the original observation: " + taskView().Detail);
                Console.WriteLine("PASS a true purchase uses its explicit budget; quoted or queried limits cannot spend, and a conditional limit waits for wood.");
                Console.WriteLine("PASS a present merchant does not turn extracted Silt into authority to sell or buy it; a real object-first sale pays the companion.");

                void RunDefault(string raw, string operation, Dictionary<string, object> args, bool accepted = true)
                {
                    send(raw, null, new Func<string, string>[]
                    {
                        _ => Turn(Use("default-meaning", "interpret_player_request", Fields(("act", "commission"),
                            ("evidence", raw), ("effects", new[] { Fields(("effect", operation), ("scope", args)) })))),
                        _ => Turn(Use("default-submit", "start_local_task", Fields(("operation", operation), ("arguments", args)))),
                        wire =>
                        {
                            string receipt = ToolReceipt(wire, "default-submit");
                            Require(receipt.Contains(accepted ? "accepted" : "rejected"), "native admission matches the request: " + receipt);
                            return Text("按实际动作处理。");
                        }
                    });
                    if (accepted)
                    {
                        for (int tick = 0; tick < 150 && taskView().IsActive; tick++) scene.StepOwner(Vector2.Zero);
                        Require(taskView().State == "succeeded", "the original default consumer settles: " + taskView().Detail);
                    }
                }

                body.inventory[23] = new Item(ItemID.HerbBag) { stack = 100 };
                string bag = Lang.GetItemNameValue(ItemID.HerbBag);
                string openOnlyOne = "打开1个" + bag + "而不是99个" + bag + "。";
                RunDefault(openOnlyOne, "open_container", Fields(("item_type", (int)ItemID.HerbBag), ("amount", 99)), accepted: false);
                RunDefault("卖1个" + bag + "给商人。", "open_container", Fields(("item_type", (int)ItemID.HerbBag), ("amount", 1)), accepted: false);
                Require(Stock(ItemID.HerbBag) == 100, "contrast amounts or selling directions cannot open native bags");
                RunDefault(openOnlyOne, "open_container", Fields(("item_type", (int)ItemID.HerbBag), ("amount", 1)));
                Require(Stock(ItemID.HerbBag) == 99 && taskView().Attempts.Single().Completed == 1,
                    "the correct open consumes exactly one real bag");
                Console.WriteLine("PASS changing the effect label or using a contrast count cannot open native bags; the authorized one consumes one.");

                var point = body.Bottom.ToTileCoordinates();
                point.Y--;
                Main.sittingManager = new AnchoredEntitiesCollection();
                Terraria.Tile bottom = Main.tile[point.X, point.Y];
                Terraria.Tile top = Main.tile[point.X, point.Y - 1];
                try
                {
                    var bottomChair = new Tile { type = TileID.Chairs, frameX = 18, frameY = 18 };
                    var topChair = new Tile { type = TileID.Chairs, frameX = 18 };
                    bottomChair.active(true);
                    topChair.active(true);
                    Main.tile[point.X, point.Y] = bottomChair;
                    Main.tile[point.X, point.Y - 1] = topChair;
                    body.sitting.SitDown(body, point.X, point.Y);
                    Require(body.sitting.isSitting, "native fixture seats the body on the actual chair");
                    int settledCount = ((System.Collections.IDictionary)Get(host, "taskLedger")).Count;
                    RunDefault("这把椅子给我看看。", "use_furniture", Fields(("action", "stand")), accepted: false);
                    RunDefault("搜索我周围50格的怪。", "clear_area", Fields(("radius", 50)), accepted: false);
                    Require(body.sitting.isSitting && ((System.Collections.IDictionary)Get(host, "taskLedger")).Count == settledCount,
                        "mere inspection never stands the body up or submits a combat task");
                    RunDefault("这把椅子上已经坐够了，现在请站起来。", "use_furniture", Fields(("action", "stand")));
                    Require(!body.sitting.isSitting, "stand releases the real seat without requiring a target");
                }
                finally
                {
                    Main.tile[point.X, point.Y] = bottom;
                    Main.tile[point.X, point.Y - 1] = top;
                }

                var angler = new NPC();
                angler.SetDefaults(NPCID.Angler);
                angler.whoAmI = slot;
                angler.active = true;
                angler.Center = body.Center + new Vector2(28f, 0f);
                Main.npc[slot] = angler;
                Main.anglerQuest = 10;
                Main.anglerQuestFinished = true;
                Main.anglerWhoFinishedToday = new List<string> { Main.LocalPlayer.name };
                body.anglerQuestsFinished = 4;
                int fish = Main.anglerQuestItemNetIDs[Main.anglerQuest];
                body.inventory[22] = new Item(fish) { stack = 2 };
                RunDefault("今天这条任务鱼，替我交给渔夫吧。", "turn_in_angler", Fields());
                Require(Stock(fish) == 1 && body.anglerQuestsFinished == 5 && Main.anglerWhoFinishedToday.Contains(body.name),
                    "the unique nearby Angler accepts the real companion fish without a model-selected NPC");
                Console.WriteLine("PASS furniture stand without a target and real daily fish turn-in to the single eligible Angler.");
            }
            finally { Main.npc[slot] = old; }
        }
    }
}
