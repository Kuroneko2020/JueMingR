using System;
using System.Linq;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeCompanionGoalSemanticsChecks
    {
        private static void CheckCombatTakeover(object host, CompanionProfile profile,
            NativeCompanionVerticalFollowChecks.Scenario scene, Action<string, Action, Func<string, string>[]> send,
            Func<CompanionTaskSnapshot> taskView)
        {
            Lighting.Mode = Terraria.Graphics.Light.LightMode.Color;
            PopupText.popupText = Enumerable.Range(0, 20).Select(_ => new PopupText()).ToArray();
            NativeCompanionCommandSemanticsChecks.PrepareAreaCombatDrops();
            Player worker = scene.Body;
            worker.inventory[41] = new Item(ItemID.VenusMagnum);
            worker.inventory[54] = new Item(ItemID.MusketBall) { stack = 40 };
            worker.inventory[12] = new Item();
            Require((bool)Call(host, "SetBehavior", profile.Id, new CompanionBehavior
            {
                Follow = true,
                AttackEnabled = true,
                HealthRecoveryEnabled = false,
                MainWeapons = new[] { new CompanionWeaponPreference(ItemID.VenusMagnum, 0, 41) }
            }), "main weapon and attack settings are genuinely enabled");

            const int targetSlot = 17;
            var prior = Main.npc[targetSlot];
            var target = Main.npc[targetSlot] = new NPC();
            NativeCompanionNavigationChecks.InitializeTarget(target, targetSlot, worker.Center + new Vector2(135f, 0));
            target.damage = 0;
            target.life = target.lifeMax = 55;
            target.dontTakeDamage = true;
            try
            {
                const string stop = "先停火";
                const string clear = "拿到凝胶以后清理我周围50格的怪";
                const string raw = stop + "，随后" + clear + "。";
                var area = Fields(("radius", 50));
                object Condition(bool execution = false)
                {
                    var condition = Fields(("observation", "has_item"), ("arguments", Fields(("item_type", (int)ItemID.Gel))),
                        ("expected", true), ("wait", true));
                    if (execution) condition["timeout_ticks"] = 1200;
                    return condition;
                }
                var effects = new object[]
                {
                    Fields(("effect", "cease_fire"), ("evidence", stop)),
                    Fields(("effect", "clear_area"), ("scope", area), ("evidence", clear), ("condition", Condition()))
                };
                var steps = new object[]
                {
                    Fields(("operation", "cease_fire")),
                    Fields(("operation", "clear_area"), ("arguments", area), ("condition", Condition(execution: true)))
                };
                send(raw, null, new Func<string, string>[]
                {
                    _ => Turn(Use("combat-meaning", "interpret_player_request",
                        Fields(("act", "commission"), ("evidence", raw), ("effects", effects)))),
                    _ => Turn(Use("combat-submit", "start_local_task", Fields(("steps", steps)))),
                    wire =>
                    {
                        string receipt = ToolReceipt(wire, "combat-submit");
                        Require(receipt.Contains("accepted"), "the real chat admitted both ordered effects: " + receipt);
                        return Text("按顺序执行。");
                    }
                });
                var accepted = taskView();
                bool AttackEnabled() => (bool)Call(host, "TaskAttackEnabled", scene.Actor);
                void Frame()
                {
                    scene.StepOwner(Vector2.Zero);
                    if (target.active)
                    {
                        bool server = Main.dedServ;
                        try
                        {
                            Main.dedServ = true;
                            target.UpdateNPC(targetSlot);
                        }
                        finally { Main.dedServ = server; }
                    }
                    NativeCompanionNavigationChecks.UpdateOwnedShots(worker);
                }
                for (int frame = 0; frame < 25; frame++)
                {
                    Frame();
                    Require(!AttackEnabled() && !worker.controlUseItem && worker.inventory[54].stack == 40,
                        "the sealed cease-fire really suppresses weapon input while the next step waits on inventory");
                }
                Require(taskView().Attempts.Any(row => row.Operation == "cease_fire" && row.State == "succeeded") &&
                    !taskView().Attempts.Any(row => row.Operation == "clear_area"),
                    "only the cease-fire is executed before its authorized successor is eligible");
                worker.inventory[12] = new Item(ItemID.Gel);
                for (int frame = 0; frame < 90 && taskView().IsActive; frame++)
                {
                    Frame();
                    Require(!AttackEnabled() && !worker.controlUseItem && worker.inventory[54].stack == 40,
                        "an observed but currently invulnerable target cannot take over the cease-fire");
                }
                Require(taskView().IsActive && taskView().Attempts.Any(row => row.Operation == "clear_area"),
                    "the already admitted clear-area is waiting on its actual target, not skipped");
                target.dontTakeDamage = false;
                bool pressed = false;
                for (int frame = 0; frame < 260 && taskView().IsActive; frame++)
                {
                    Frame();
                    pressed |= worker.controlUseItem;
                }
                var complete = taskView();
                Require(complete.TaskId == accepted.TaskId && complete.State == "succeeded" && complete.Attempts.Last().Completed == 1 &&
                    pressed && worker.inventory[54].stack < 40 && target.life <= 0,
                    "the eligible native controller takes over in the same goal and really spends ammunition and defeats the enemy: " + complete.Detail);
                Console.WriteLine("PASS same sealed cease-fire then clear-area: no shot until an eligible native receiver, then real ammunition debit and defeat.");
            }
            finally { Main.npc[targetSlot] = prior; }
        }
    }
}
