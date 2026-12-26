using System;
using JueMingR.Platform.Companions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static partial class NativeBlueprintBuildChecks
    {
        private static void ConstructionHook(object context, object host, object input, object actor,
            Player owner, Player body, Player other, Func<object> dispatch, Func<bool> following)
        {
            var crew = Get(context, "Companions");
            var profile = (CompanionProfile)Get(actor, "Profile");
            var original = profile.Behavior.Clone();
            var nav = Get(Get(actor, "Behavior"), "Navigator");
            var mobility = Get(actor, "Mobility");
            var gear = body.miscEquips[4];
            var terrain = Main.tile;
            const int floor = 110, column = 100;
            try
            {
                Run(ItemID.ThornHook, 23, work: true);
                Run(ItemID.SpookyHook, 23, blockRight: true);
                Run(ItemID.GrapplingHook, 14);
                Run(ItemID.ThornHook, 23, blockRight: true, closed: true);
                ConstructionSupportRuns(context,host,input,actor,owner,body,other,dispatch,following,Tick);
            }
            finally
            {
                Main.tile = terrain;
                body.miscEquips[4] = gear;
                Call(crew, "SetBehavior", profile.Id, original);
            }

            void Run(int item, int height, bool work = false, bool blockRight = false, bool closed = false)
            {
                int row = floor - height;
                if (body.mount.Active) body.mount.Dismount(body);
                Main.tile = (Tile[,])terrain.Clone();
                for (int x = 42; x < 155; x++)
                for (int y = 45; y < 119; y++)
                {
                    Main.tile[x,y] = new Tile();
                    if (y >= floor || x == column && y == row ||
                        y >= row - 1 && (blockRight && x == column + 2 || closed && x == column - 2))
                        NativeToolsChecks.Tile(x, y, TileID.Stone);
                }
                const int target = column + 3;
                foreach (var slot in body.inventory) slot.TurnToAir();
                foreach (var slot in body.armor) slot.TurnToAir();
                body.miscEquips[3] = new Item();
                var tool = body.miscEquips[4] = new Item(item);
                bool oldHook = Main.projHook[tool.shoot];
                Main.projHook[tool.shoot] = true;
                try
                {
                    Call(host, "ClearProjection");
                    Require((bool)Call(crew, "SetBehavior", profile.Id, new CompanionBehavior {
                        Follow = !work, AttackEnabled = false, HealthRecoveryEnabled = false, AutoTeleportEnabled = false
                    }), "independent grapple trial with no automatic teleport");
                    if (work)
                    {
                        body.inventory[0].SetDefaults(ItemID.IronPickaxe);
                        NativeToolsChecks.Tile(target, row, TileID.Stone);
                    }
                    body.Bottom = owner.Bottom = new Vector2(column * 16 + 8, floor * 16);
                    other.Bottom = new Vector2(68 * 16, floor * 16);
                    foreach (var p in new[] { owner, body, other })
                    {
                        p.velocity = Vector2.Zero;
                        p.fallStart = p.fallStart2 = (int)(p.position.Y / 16);
                    }
                    Call(nav, "ResetPosition");
                    Call(mobility, "Reset", Get(actor, "Generation"));
                    NativeQuickItemChecks.Sample(input, Array.Empty<Keys>());
                    for (int i = 0; i < 3; i++) Tick();
                    Vector2 goal = owner.Bottom = new Vector2(column * 16 + 8, row * 16);
                    owner.fallStart = owner.fallStart2 = (int)(owner.position.Y / 16);
                    object job = null;
                    if (work)
                    {
                        // Empty space in the selected column keeps dispatch
                        // local. Only the distant stone is actual work.
                        Call(host, "ToggleRed");
                        Call(host, "AcceptRedPointer", true, false, target, row, 200, 160);
                        Call(host, "AcceptRedPointer", false, true, target, floor - 1, 200, 160);
                        Call(host, "CommitRed");
                        Require(!(bool)Get(dispatch(), "Recalling"), "no recall during local dispatch");
                        job = Get(actor, "TaskWork");
                    }

                    int shots = 0, steady = 0, previews = 0, peak = 0;
                    bool attached = false, released = false, live = false;
                    float launchX = 0;
                    for (int tick = 0; tick < (closed ? 620 : 360); tick++)
                    {
                        if (closed && tick == 360)
                        {
                            Require(shots == 1 && attached && released && !live && GetOptional(nav, "ReservedHook") == null &&
                                body.Bottom.Y == floor * 16 && previews == 0, "blocked sides do not loop or spend an air forecast");
                            Console.WriteLine($"COMPANION hook closed tick={tick} shots={shots} feet={body.Bottom} previews={previews}");
                            // Only open the outer left column. Keep the same
                            // body, owner, anchor and navigator's failed attempt.
                            for (int y = row - 1; y < floor; y++) Main.tile[column - 2,y].ClearEverything();
                            shots = 0;
                            attached = released = false;
                        }
                        var before = body.Bottom;
                        Tick();
                        var hook = (Projectile)GetOptional(mobility, "Hook");
                        bool alive = hook?.active == true;
                        if (alive && !live) { shots++; launchX = before.X; }
                        if (alive && hook.ai[0] == 2f && hook.Center.ToTileCoordinates() == new Point(column, row))
                            attached = true;
                        released |= attached && live && !alive && body.controlJump;
                        live = alive;
                        int steps = (int)Get(nav, "OverheadSteps");
                        if (steps > 0) previews++;
                        peak = Math.Max(steps, peak);
                        Require(owner.Bottom == goal && Main.tile[column,row].active() && Vector2.Distance(before, body.Bottom) < 24 &&
                            !body.dead && !(bool)Get(actor, "Faulted"), "native ascent preserves the stationary owner and actual ledge");
                        steady = body.velocity == Vector2.Zero && body.Bottom.Y == goal.Y &&
                            Math.Abs(body.Bottom.X - goal.X) < 18 ? steady + 1 : 0;
                    }
                    Console.WriteLine($"COMPANION hook item={item} rise={height} work={work} reopened={closed} launch={launchX} shots={shots} " +
                        $"attached={attached} released={released} feet={body.Bottom} steady={steady} previews={previews} peak={peak}");
                    Require(shots == 1 && attached && released && !live && GetOptional(nav, "ReservedHook") == null &&
                        peak <= 512 && previews <= 2, "one owned pull and release, bounded preview at departure and detachment only");
                    Require(steady >= 50 && previews == 2 && (!blockRight || launchX < goal.X),
                        "autonomous hook reaches and keeps actual top contact, including a newly opened side");
                    if (work) Require((string)Get(job, "State") == "succeeded" && !Main.tile[target,row].active() &&
                        GetOptional(actor, "TaskWork") == null && GetOptional(actor, "TaskWorldHand") == null && following(),
                        "reach the work, mine the target with the real hand and resume Follow without a second shot");
                }
                finally
                {
                    body.RemoveAllGrapplingHooks();
                    Main.projHook[tool.shoot] = oldHook;
                }
            }

            // The isolated CPU fixture has no world projectile pass. Preserve
            // the native order so attachment is visible on the next Update.
            void Tick()
            {
                Step(context, input);
                body.Update(body.whoAmI);
                var hook = (Projectile)GetOptional(mobility, "Hook");
                if (hook?.active == true)
                {
                    int previous = Main.ProjectileUpdateLoopIndex;
                    try { Main.ProjectileUpdateLoopIndex = hook.whoAmI; hook.Update(hook.whoAmI); }
                    finally { Main.ProjectileUpdateLoopIndex = previous; }
                }
                other.Update(other.whoAmI);
            }
        }
    }
}
