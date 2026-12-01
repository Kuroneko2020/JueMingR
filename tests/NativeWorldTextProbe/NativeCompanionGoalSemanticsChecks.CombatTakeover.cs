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
            for (int i = 0; i < 58; i++) worker.inventory[i] = new Item();
            worker.inventory[41] = new Item(ItemID.VenusMagnum);
            Require((bool)Call(host, "SetBehavior", profile.Id, new CompanionBehavior
            {
                Follow = true,
                AttackEnabled = true,
                HealthRecoveryEnabled = false,
                MainWeapons = new[] { new CompanionWeaponPreference(ItemID.VenusMagnum, 0, 41) }
            }), "main weapon and attack settings are genuinely enabled");

            const int targetSlot = 17;
            const int reachableSlot = 18;
            var prior = Main.npc[targetSlot];
            var priorReachable = Main.npc[reachableSlot];
            var target = Main.npc[targetSlot] = new NPC();
            NativeCompanionNavigationChecks.InitializeTarget(target, targetSlot, worker.Center + new Vector2(135f, 0));
            target.damage = 0;
            target.life = target.lifeMax = 55;
            target.dontTakeDamage = true;
            var reachable = Main.npc[reachableSlot] = new NPC();
            NativeCompanionNavigationChecks.InitializeTarget(reachable, reachableSlot, worker.Center + new Vector2(160f, 0));
            reachable.damage = 0;
            reachable.life = reachable.lifeMax = 55;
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
                void Order(string text, object[] orderedEffects, object[] orderedSteps) => send(text, null, new Func<string, string>[]
                {
                    _ => Turn(Use("combat-meaning", "interpret_player_request",
                        Fields(("act", "commission"), ("evidence", text), ("effects", orderedEffects)))),
                    _ => Turn(Use("combat-submit", "start_local_task", Fields(("steps", orderedSteps)))),
                    wire =>
                    {
                        string receipt = ToolReceipt(wire, "combat-submit");
                        Require(receipt.Contains("accepted"), "the real chat admitted both ordered effects: " + receipt);
                        return Text("按顺序执行。");
                    }
                });
                Order(raw, effects, steps);
                var accepted = taskView();
                bool AttackEnabled() => (bool)Call(host, "TaskAttackEnabled", scene.Actor);
                void Frame()
                {
                    scene.StepOwner(Vector2.Zero);
                    bool server = Main.dedServ;
                    try
                    {
                        Main.dedServ = true;
                        if (target.active) target.UpdateNPC(targetSlot);
                        if (reachable.active) reachable.UpdateNPC(reachableSlot);
                    }
                    finally { Main.dedServ = server; }
                    NativeCompanionNavigationChecks.UpdateOwnedShots(worker);
                }
                for (int frame = 0; frame < 25; frame++)
                {
                    Frame();
                    Require(!AttackEnabled() && !worker.controlUseItem,
                        "the sealed cease-fire really suppresses weapon input while the next step waits on inventory");
                }
                Require(taskView().Attempts.Any(row => row.Operation == "cease_fire" && row.State == "succeeded") &&
                    !taskView().Attempts.Any(row => row.Operation == "clear_area"),
                    "only the cease-fire is executed before its authorized successor is eligible");
                worker.inventory[12] = new Item(ItemID.Gel);
                bool consideredReachable = false;
                for (int frame = 0; frame < 1020 && taskView().IsActive; frame++)
                {
                    Frame();
                    var controller = GetOptional(scene.Actor, "TaskCombat");
                    consideredReachable |= controller != null && ReferenceEquals(GetOptional(controller, "Target"), reachable);
                    Require(!AttackEnabled() && !worker.controlUseItem,
                        "both candidates preserve cease-fire without ammo: frame=" + frame + ", enabled=" + AttackEnabled() +
                        ", used=" + worker.controlUseItem + ", held=" + worker.HeldItem.type + ", ready=" + consideredReachable +
                        ", task=" + taskView().Detail);
                }
                var failed = taskView();
                Require(consideredReachable && failed.TaskId == accepted.TaskId && failed.State == "partial" && reachable.life == 55 &&
                    !AttackEnabled(), "the invulnerable candidate cannot starve the second; failed firearm intake leaves the hold in force");
                worker.inventory[54] = new Item(ItemID.MusketBall) { stack = 40 };
                for (int frame = 0; frame < 36; frame++) Frame();
                Require(reachable.life == 55 && worker.inventory[54].stack == 40 && !AttackEnabled(),
                    "supplying ammunition after the failed order does not resume ordinary attacks");
                target.active = false;
                const string retry = "现在清理我周围50格的怪。";
                Order(retry, new[] { Fields(("effect", "clear_area"), ("scope", area)) },
                    new[] { Fields(("operation", "clear_area"), ("arguments", area)) });
                var retried = taskView();
                bool pressed = false;
                for (int frame = 0; frame < 260 && taskView().IsActive; frame++)
                {
                    Frame();
                    pressed |= worker.controlUseItem;
                }
                var complete = taskView();
                Require(complete.TaskId == retried.TaskId && complete.State == "succeeded" && complete.Attempts.Last().Completed == 1 &&
                    pressed && worker.inventory[54].stack < 40 && reachable.life <= 0 && AttackEnabled(),
                    "the later authorized actual native attack consumes the hold, spends ammunition and defeats the enemy: " + complete.Detail);
                Console.WriteLine("PASS clear-area rotates past an invulnerable target; no-ammo attempt preserves cease-fire, and explicit retry defeats the next enemy natively.");
            }
            finally
            {
                Main.npc[targetSlot] = prior;
                Main.npc[reachableSlot] = priorReachable;
            }
        }
    }
}
