using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeCompanionWorldRepairChecks
    {
        private sealed class RankedFishingProbe
        {
            private readonly object host, actor, memory;
            private readonly Player human, body;
            private readonly CompanionTaskIdentity id;
            private readonly int surface, baseline;
            private readonly Action tick, Index;
            private readonly Action<Rectangle> Pool;
            private readonly Func<int, int, object> PlaceStart;
            private readonly Func<string, object, Dictionary<string, object>, CompanionTaskSnapshot> Start;
            private readonly Action<CompanionTaskSnapshot, Projectile> RetireMeasuredLine;

            internal RankedFishingProbe(object host, Player human, Player body, object actor,
                CompanionTaskIdentity id, object memory, int surface, int baseline, Action tick, Action<Rectangle> pool,
                Func<int, int, object> placeStart, Action index,
                Func<string, object, Dictionary<string, object>, CompanionTaskSnapshot> start,
                Action<CompanionTaskSnapshot, Projectile> retireMeasuredLine)
            {
                this.host = host;
                this.human = human;
                this.body = body;
                this.actor = actor;
                this.id = id;
                this.memory = memory;
                this.surface = surface;
                this.baseline = baseline;
                this.tick = tick;
                Pool = pool;
                PlaceStart = placeStart;
                Index = index;
                Start = start;
                RetireMeasuredLine = retireMeasuredLine;
            }

            internal void CheckFishingBankAngles()
            {
                Pool(new Rectangle(210, surface, 27, 6));
                for (int x = 205; x <= 242; x++) NativeToolsChecks.Tile(x, surface - 4, TileID.Platforms);
                var anchor = PlaceStart(226, 208);
                body.Bottom = new Vector2(208 * 16 + 8, (surface - 4) * 16);
                Call(Get(actor, "Behavior"), "PositionChanged", body);
                Index();
                var task = Start("同一水池两处实际钓位与抛角接续", anchor, new Dictionary<string, object>
                { ["liquid"] = "water", ["purpose"] = "fish", ["relative_to"] = "here", ["radius"] = 40 });
                var hook = new Harmony("JueMingR.Tests.FishingAngleReceipt");
                var outlet = AccessTools.Method(host.GetType(), "TryFishingAim");
                allowNativeSiteAim = candidate => !ReferenceEquals(candidate, actor);
                hook.Patch(outlet, prefix: new HarmonyMethod(typeof(NativeCompanionWorldRepairChecks), nameof(NativeSiteAimGate)));
                try
                {
                    var initial = AwaitForecast(null, 4300);
                    var work = Get(Get(Get(actor, "TaskWork"), "Current"), "State");
                    var firstCast = Get(initial, "Cast");
                    var firstAim = (Vector2)Get(firstCast, "Aim");
                    var initialOrigin = (Vector2)Get(firstCast, "origin");
                    var firstFeet = (Vector2)Get(firstCast, "feet");
                    var line = Get(actor, "FishingLine");
                    var fixedRevision = (int)Get(memory, "SiteTerrainStamp");
                    var cached = GetOptional(GetOptional(work, "ArcRejections") ?? work, "Angles") as IDictionary;
                    SimulatedReceipt(false);
                    Require(cached?.Count != 1, "a temporary missing confirmation has no reusable negative proof");

                    // Restore the fixture's identical initial native
                    // pose for the deterministic known-mismatch input.
                    RebuildAt(firstFeet);
                    var proofActivity = AwaitForecast(initial, 1000);
                    var proofCast = Get(proofActivity, "Cast");
                    Require((Vector2)Get(proofCast, "Aim") == firstAim && (Vector2)Get(proofCast, "origin") == initialOrigin,
                        "a new activity may retry the temporarily unconfirmed angle at the same actual launch pose");
                    SimulatedReceipt(true);

                    int firstColumn = firstFeet.ToTileCoordinates().X;
                    int opposite = firstColumn < 225 ? 238 : 208;
                    MoveBank(new Vector2(opposite * 16 + 8, firstFeet.Y));
                    var across = AwaitForecast(proofActivity, 2200);
                    var acrossFeet = body.Bottom;
                    Require(Math.Abs(acrossFeet.X - firstFeet.X) >= 8 * 16, "the companion visits the other bank with its real body and task travel");
                    MoveBank(firstFeet);
                    var returned = AwaitForecast(across, 2400);
                    Vector2 nativeReturn = body.Bottom;
                    Require(Vector2.Distance(nativeReturn, firstFeet) <= 20, "normal task navigation returns to the original supported bank");
                    NativeToolsChecks.Tile(68, 78, TileID.Stone);
                    Call(memory, "Mark", new Rectangle(68, 78, 1, 1), true);

                    // Physical arrivals can have different subpixels.
                    // Verify cache identity at the exact same observed
                    // supported feet; leave replacement flight vanilla.
                    RebuildAt(firstFeet);
                    var replay = AwaitForecast(returned, 1400);
                    var replacement = Get(replay, "Cast");
                    var replacementAim = (Vector2)Get(replacement, "Aim");
                    Console.WriteLine($"DEEP196 ANGLES deterministic=transient+wrong-wet A={firstFeet} origin={initialOrigin} B={acrossFeet} " +
                        $"nativeReturn={nativeReturn} replayOrigin={Get(replacement, "origin")} first={firstAim} next={replacementAim} proof={cached?.Count ?? 0}");
                    Require((Vector2)Get(replacement, "origin") == initialOrigin && replacementAim != firstAim && cached?.Count == 1,
                        "different activities at identical physical launch conditions reuse the proved negative, despite an unrelated edit");
                    allowNativeSiteAim = null;
                    Projectile wet = null;
                    object issued = null;
                    for (int i = 0; i < 2600 && Read(host, id, task.TaskId).IsActive && wet == null; i++)
                    {
                        tick();
                        var possible = NativeCompanionFishingLineChecks.WetBobber(body);
                        if (!(GetOptional(line, "Confirmed") is bool confirmed) || !confirmed || possible == null) continue;
                        wet = possible;
                        issued = GetOptional(line, "IssuedCast");
                    }
                    Console.WriteLine($"DEEP196 ANGLES native replacement wet={wet?.Center.ToTileCoordinates()} issued={GetOptional(issued ?? line, "Aim")} " +
                        $"owner={wet?.owner} sameTask={Read(host, id, task.TaskId).TaskId == task.TaskId}");
                    Require(wet != null && wet.owner == body.whoAmI && wet.Center.ToTileCoordinates().X >= 211 &&
                        wet.Center.ToTileCoordinates().X <= 235 && issued != null && (Vector2)Get(issued, "Aim") != firstAim,
                        "an alternative real ItemCheck cast wets an owned native projectile on the same commission");
                    RetireMeasuredLine(task, wet);

                    void SimulatedReceipt(bool knownWrongWet)
                    {
                        var current = Get(actor, "Fishing");
                        var arc = Get(current, "Cast");
                        var method = AccessTools.Method(host.GetType(), "FishingCastUnconfirmed");
                        Set(line, "CastActivity", current);
                        bool exact = method.GetParameters().Length == 2;
                        if (exact)
                        {
                            Set(line, "IssuedCast", arc);
                            Set(line, "FlightBounds", Get(arc, "ReadBounds"));
                            Set(line, "CastTerrainRevision", fixedRevision);
                            Set(line, "RankedWetMismatch", knownWrongWet);
                            if (AccessTools.Field(line.GetType(), "CastExactPose") != null) Set(line, "CastExactPose", true);
                        }
                        method.Invoke(host, exact ? new[] { actor, line } : new[] { actor });
                        if (exact) AccessTools.Method(host.GetType(), "ClearFishingCastReceipt").Invoke(null, new[] { line });
                        else Set(line, "CastActivity", null);
                    }

                    object AwaitForecast(object previous, int limit)
                    {
                        for (int i = 0; i < limit && Read(host, id, task.TaskId).IsActive; i++)
                        {
                            tick();
                            var current = GetOptional(actor, "Fishing");
                            if (current != null && !ReferenceEquals(previous, current) &&
                                GetOptional(current, "Cast") is object arc && (bool)Get(arc, "Found")) return current;
                        }
                        throw new InvalidOperationException("a real stance did not prepare a next forecast: " +
                            body.Bottom + " " + Read(host, id, task.TaskId).Detail);
                    }

                    void RebuildAt(Vector2 feet)
                    {
                        body.Bottom = feet;
                        body.velocity = Vector2.Zero;
                        Call(Get(actor, "Behavior"), "PositionChanged", body);
                        MoveBank(feet, arrived: true);
                    }

                    void MoveBank(Vector2 feet, bool arrived = false)
                    {
                        var column = feet.ToTileCoordinates();
                        var arrival = Activator.CreateInstance(AccessTools.Inner(host.GetType(), "ArrivalSearch"), true);
                        Set(arrival, "X", column.X);
                        Set(arrival, "Y", surface);
                        Set(arrival, "HorizontalRadius", 20);
                        Set(arrival, "VerticalRadius", 12);
                        Set(arrival, "ResourceBounds", new Rectangle(211, surface, 25, 1));
                        Set(arrival, "SiteWater", new Point(224, surface));
                        Call(host, "MoveSiteFishingBank", actor, work, 0, arrival);
                        var travel = Activator.CreateInstance(AccessTools.Inner(host.GetType(), "TaskTravel"), true);
                        Set(travel, "Feet", feet);
                        Set(travel, "Arrived", arrived);
                        Call(host, "SetTaskTravel", actor, travel);
                    }
                }
                finally
                {
                    allowNativeSiteAim = null;
                    hook.Unpatch(outlet, HarmonyPatchType.Prefix, hook.Id);
                }
            }

            internal void CheckFishingRodRank()
            {
                Pool(new Rectangle(174, surface, 63, 30));
                Pool(new Rectangle(256, surface, 14, 7));
                // From the east, water A is closer to the reference but
                // its only candidate stands are east of a tall bank.
                // The west bank and pool bottom are outside the search.
                for (int x = 236; x <= 237; x++)
                    for (int y = 116; y < baseline; y++) NativeToolsChecks.Tile(x, y, TileID.Stone);
                var scope = new Dictionary<string, object>
                { ["liquid"] = "water", ["purpose"] = "fish", ["relative_to"] = "here", ["radius"] = 40 };
                var oldItem = human.inventory[24];
                var oldMouse = Main.mouseItem;
                var anchor = PlaceStart(240, 246);
                Index();
                Main.mouseItem = new Item();
                try
                {
                    var before = Start("先验证原竿最近合法水面", anchor, scope);
                    var oldWet = FirstWet(before, 6400, out int oldFrames);
                    int oldX = oldWet?.Center.ToTileCoordinates().X ?? -1;
                    Console.WriteLine($"DEEP196 ROD original wood wet={oldX} frames={oldFrames} feet={body.Bottom} detail={Read(host, id, before.TaskId).Detail}");
                    Require(oldX >= 257 && oldX <= 268, "the original wood rod actually reaches B first");
                    var oldLine = Get(actor, "FishingLine");
                    var oldActivity = Get(oldLine, "CastActivity");
                    var oldRod = Get(oldLine, "Rod");
                    var floatKey = oldWet.key;
                    Trade(ItemID.SittingDucksFishingRod);
                    for (int i = 0; i < 28; i++) tick();
                    Require((bool)Get(oldLine, "Confirmed") && ReferenceEquals(Get(oldLine, "CastActivity"), oldActivity) &&
                        ReferenceEquals(Get(oldLine, "Rod"), oldRod) && NativeCompanionFishingLineChecks.WetBobber(body)?.key.Equals(floatKey) == true,
                        "a genuine stronger rod handoff does not reassign the native live old float");
                    RetireMeasuredLine(before, oldWet);

                    anchor = PlaceStart(240, 246);
                    var next = Start("留原任务重新比较已交接的实物渔具", anchor, scope);
                    var outlet = AccessTools.Method(host.GetType(), "TryFishingAim");
                    var hook = new Harmony("JueMingR.Tests.RankedSiteRodTrade");
                    int pendingB = -1, handoffAt = -1;
                    object originalPond = null;
                    object unchangedWork = null;
                    object originalCast = null;
                    uint dirtAt = 0;
                    allowNativeSiteAim = onActor =>
                    {
                        if (!ReferenceEquals(onActor, actor) || handoffAt >= 0 ||
                            !(GetOptional(actor, "Fishing") is object activity) ||
                            !(GetOptional(activity, "Cast") is object arc) || !(bool)Get(arc, "Found") ||
                            (bool)Get(activity, "CompareSiteCast")) return true;
                        var wet = (Point)Get(arc, "WetCell");
                        if (wet.X < 257 || wet.X > 268) return true;
                        object work = Get(Get(Get(actor, "TaskWork"), "Current"), "State");
                        if (pendingB < 0)
                        {
                            pendingB = wet.X;
                            originalPond = Get(work, "Pond");
                            unchangedWork = work;
                            originalCast = arc;
                            Trade(ItemID.DirtBlock);
                            dirtAt = Main.GameUpdateCount;
                            return false;
                        }
                        if (Main.GameUpdateCount == dirtAt) return false;
                        Require(ReferenceEquals(work, unchangedWork) && ReferenceEquals(Get(work, "Pond"), originalPond) &&
                            ReferenceEquals(arc, originalCast), "an unrelated actual backpack transfer keeps the executable trajectory through a real update");
                        // Both handoffs reach the real inventory outlet
                        // before the host can publish a new native cast.
                        Trade(ItemID.SittingDucksFishingRod);
                        handoffAt = (int)Main.GameUpdateCount;
                        Console.WriteLine($"DEEP196 ROD trade before native use x={wet.X} frame={handoffAt} feet={body.Bottom}");
                        return true;
                    };
                    hook.Patch(outlet, prefix: new HarmonyMethod(typeof(NativeCompanionWorldRepairChecks), nameof(NativeSiteAimGate)));
                    try
                    {
                        var newWet = FirstWet(next, 8000, out int newFrames);
                        int newX = newWet?.Center.ToTileCoordinates().X ?? -1;
                        var after = Read(host, id, next.TaskId);
                        Console.WriteLine($"DEEP196 ROD old={oldX} pretrade={pendingB} new={newX} frames={newFrames} task={after.TaskId} " +
                            $"oldOwner={ReferenceEquals(Get(oldLine, "CastActivity"), oldActivity)} detail={after.Detail}");
                        Require(handoffAt >= 0 && unchangedWork != null && after.TaskId == next.TaskId && newX >= 211 && newX <= 235 &&
                            ((Item)Get(oldLine, "Rod")).type == ItemID.SittingDucksFishingRod,
                            "changing between supported rods reopens the former A candidate before the first own native wet float");
                        RetireMeasuredLine(next, newWet);
                    }
                    finally
                    {
                        allowNativeSiteAim = null;
                        hook.Unpatch(outlet, HarmonyPatchType.Prefix, hook.Id);
                    }
                }
                finally { human.inventory[24] = oldItem; Main.mouseItem = oldMouse; }

                void Trade(int type)
                {
                    human.inventory[24] = new Item(type);
                    Require((bool)Call(host, "Transfer", id.ProfileId, true, CompanionInventoryArea.Inventory, 24, true) &&
                        human.inventory[24].IsAir && body.inventory.Any(item => item.type == type && !item.IsAir),
                        "the owner actually hands a native item to the same companion backpack: " + type);
                }

                Projectile FirstWet(CompanionTaskSnapshot task, int limit, out int frames)
                {
                    for (frames = 0; frames < limit && Read(host, id, task.TaskId).IsActive; frames++)
                    {
                        tick();
                        if (NativeCompanionFishingLineChecks.WetBobber(body) is Projectile real) return real;
                        if (frames > 0 && frames % 1200 == 0)
                        {
                            var work = GetOptional(Get(Get(actor, "TaskWork"), "Current"), "State");
                            var chosen = work == null ? null : GetOptional(work, "Chosen");
                            Console.WriteLine($"DEEP196 ROD progress f={frames} feet={body.Bottom} point={GetOptional(chosen ?? actor, "Point")} " +
                                $"detail={Read(host, id, task.TaskId).Detail}");
                        }
                    }
                    return null;
                }
            }
        }
    }
}
