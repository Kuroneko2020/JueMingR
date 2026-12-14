using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using HarmonyLib;
using JueMingR.Features.Companions;
using JueMingR.Platform.Companions;
using JueMingR.Platform.Hotkeys;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using Terraria.IO;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeCompanionSharedRosterChecks
    {
        private static Guid heldProfile;
        private static ManualResetEventSlim saveEntered, allowSave;

        internal static void Run(object context)
        {
            NativeCombatAimChecks.Initialize();
            new Harmony("JueMingR.Tests.QuickItemOutlets").Unpatch(AccessTools.Method(typeof(Player), "Spawn"),
                HarmonyPatchType.Prefix, "JueMingR.Tests.QuickItemOutlets");
            Main.spawnTileX = 60; Main.spawnTileY = 58;
            Main.leftWorld = Main.topWorld = 0; Main.rightWorld = Main.maxTilesX * 16; Main.bottomWorld = Main.maxTilesY * 16;
            for (int x = 2; x < 118; x++) { Main.tile[x, 60].active(true); Main.tile[x, 60].type = TileID.Stone; }
            NativeCompanionCoreLifecycleChecks.PrepareHuman();
            var host = Get(context, "Companions");
            var profiles = Get(host, "profiles");
            var humanA = Main.ActivePlayerFileData;
            var humanB = new PlayerFileData(Path.Combine(Terraria.Program.SavePath, "other-local-character.plr"), true)
            { Player = new Player { whoAmI = Main.myPlayer, active = true, name = "另一真人" } };
            void Update() { NativeQuickItemChecks.BeginWorldStep(); Call(context, "UpdateRuntime"); }
            void Saved(Guid profileId) => NativeQuickItemChecks.Until(() => { Update(); return (bool)Call(profiles, "IsSaved", profileId); });
            CompanionProfile[] Roster() => ((IEnumerable)Get(host, "Profiles")).Cast<CompanionProfile>().ToArray();

            NativeQuickItemChecks.Until(() => { Call(context, "UpdateRuntime"); return (bool)Get(profiles, "Ready"); });
            Require((bool)Call(host, "Create", "共享交割"), "first eligible human can create a shared companion");
            var id = (Guid)Get(host, "LastCreatedId");
            Saved(id);
            var profile = Roster().Single(value => value.Id == id);
            Require((bool)Call(host, "Join", id), "first human joins the saved profile");
            Require((string)Call(host, "RenameBlock", profile) == "需要AI退出世界", "an edit opened before Join no longer has write permission");
            var body = (Player)Call(host, "GetBody", id);
            body.inventory[12].SetDefaults(ItemID.Wood); body.inventory[12].stack = 27;
            long session = (long)Get(host, "CreationSessionToken"), activation = (long)Call(host, "ActivationGeneration", id);
            var gesture = host.GetType().Assembly.GetType("JueMingR.TerrariaHost.Companions.CompanionItemGesture", true);
            Require((bool)Call(host, "ItemGesture", id, false, CompanionInventoryArea.Inventory, 12, Enum.Parse(gesture, "Left")) &&
                (bool)Get(host, "HasItemGesture") && body.inventory[12].stack == 27, "the current human holds a reversible item draft");

            var barrier = new Harmony("JueMingR.Tests.SharedRosterSaveBoundary");
            var archive = Get(Get(profiles, "manager"), "archive");
            using (saveEntered = new ManualResetEventSlim())
            using (allowSave = new ManualResetEventSlim())
            {
                heldProfile = id;
                barrier.Patch(AccessTools.Method(archive.GetType(), "SaveExisting"), prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(NativeCompanionSharedRosterChecks), nameof(BeforeSave))));
                try
                {
                    humanB.SetAsActive();
                    Require(Roster().Length == 0 && !(bool)Get(host, "HasItemGesture"),
                        "a genuine file replacement revokes the old command/draft before the next update");
                    Update();
                    Require(saveEntered.Wait(5000) && !body.active, "the original body detached and its exact save is in flight");
                    var shared = Roster().Single();
                    Require((string)Call(host, "RenameBlock", shared) == "需要AI退出世界", "recall with a save in flight still owns the activation");
                    Require(shared.OwnerId == profile.OwnerId && shared.Id == id && !ReferenceEquals(humanA.Player, humanB.Player) &&
                        (long)Get(host, "CreationSessionToken") != session &&
                        !(bool)Call(host, "WeaponSelectionCurrent", id, session, activation, profile.DataEpoch, body) &&
                        !(bool)Call(host, "Join", id) && !(bool)Call(host, "DeleteCompanion", profile.OwnerId, id, session),
                        "the second eligible human sees the same physical profile, without old permission or a second live body");
                    allowSave.Set();
                    NativeQuickItemChecks.Until(() => { Update(); return !((IDictionary)Get(host, "actors")).Contains(id); });
                    var command = Call(host, "Rename", Roster().Single(), Get(host, "CreationSessionToken"), "交割改名");
                    Require(!(bool)Call(host, "Join", id), "a pending name cannot race a new activation");
                    NativeQuickItemChecks.Until(() => { Update(); return (bool)Get(command, "Completed"); });
                    Require(GetOptional(command, "Error") == null && (bool)Call(host, "Join", id), "the second human can join after the original save and rename are confirmed");
                    var received = (Player)Call(host, "GetBody", id);
                    Require(!ReferenceEquals(received, body) && received.name == "交割改名" && received.inventory[12].type == ItemID.Wood && received.inventory[12].stack == 27,
                        "one latest native inventory survives the change of human and the abandoned transfer draft");
                    Require((bool)Call(host, "Recall", id), "second human can recall the shared companion");
                    NativeQuickItemChecks.Until(() => { Update(); return !((IDictionary)Get(host, "actors")).Contains(id); });

                    var serverFile = new PlayerFileData(Path.Combine(Terraria.Program.SavePath, "server-role.plr"), false) { Player = humanB.Player };
                    serverFile.MarkAsServerSide(); serverFile.SetAsActive(); Update();
                    Require(Roster().Length == 0 && !(bool)Call(host, "Join", id) && !(bool)Get(host, "CanCreate"),
                        "a server-controlled role gains no management from the shared roster");
                    humanA.SetAsActive(); Update();
                    var restored = Roster().Single();
                    Require(restored.Id == id && restored.OwnerId == profile.OwnerId && ((Player)Call(host, "GetBody", id)).inventory[12].stack == 27,
                        "returning to a legal human reads the same updated roster entry");
                    NativeCompanionPersistenceChecks.CheckRename(profiles, restored);
                }
                finally
                {
                    allowSave.Set();
                    barrier.UnpatchAll(barrier.Id);
                    heldProfile = Guid.Empty;
                    humanA.SetAsActive(); Update();
                }
            }
            CheckLegacyBindings(host, profiles, Get(Get(context, "Shell"), "hotkeys"), Roster().Single());
            Console.WriteLine("PASS shared roster: original file and cloud-role handoff, pending save and old draft, unchanged profile ID and native items, server-role refusal.");
        }

        private static void CheckLegacyBindings(object host, object profiles, object keys, CompanionProfile seed)
        {
            // Add pre-existing same-name files to the isolated install. Request
            // the real roster worker so the Host filters both v3 selections.
            var id = new Guid("012abc11223344556677889900112233");
            var sibling = new Guid("aabbcc11223344556677889900112233");
            string path = NativeCompanionPersistenceChecks.WriteLegacySelection(seed, id);
            string other = NativeCompanionPersistenceChecks.WriteLegacySelection(seed, sibling);
            var original = File.ReadAllBytes(path);
            var manager = (CompanionProfileManager)Get(profiles, "manager");
            void Wait(Func<bool> done) => NativeQuickItemChecks.Until(() => { manager.Pump(); return done(); });
            Call(manager, "LoadRoster");
            Wait(() => !manager.Loading);
            var before = manager.Find(id);
            const string label = "小白 · 012abc";
            string Caption(CompanionProfile target) => (string)AccessTools.Method(host.GetType(), "ProfileLabel",
                new[] { typeof(CompanionProfile) }).Invoke(host, new object[] { target });
            Require(manager.CanCreate && before.Name == "小白" && before.Behavior.MainWeapons.Length == 0 &&
                Caption(before) == label, "filtered legacy profile uses a disambiguated caption");

            var bindings = (HotkeyBindings)Get(keys, "Bindings");
            var registry = (HotkeyRegistry)Get(keys, "Registry");
            void Refresh(Guid selected) => Call(Get(keys, "CompanionSettings"), "Refresh", host, bindings, selected);
            string prefix = "companions.profile." + seed.OwnerId.ToString("N") + "." + id.ToString("N") + ".";
            string life = prefix + "life";
            Refresh(id);
            Require(HotkeyChord.TryCreate((int)Keys.F19, HotkeyModifiers.None, out var chord, out _), "F19 chord");
            Require(bindings.TrySet(life, chord, null, out long binding, out _), "bind the old duplicate's recovery key");
            Wait(() => { bindings.Poll(); return !bindings.Busy; });
            Require(bindings.CompletionSucceeded && bindings.CompletionId == binding, "original binding saved");
            Refresh(id);
            // A third character can take a generated caption literally. Reserve
            // that suffix through durable deletion, without stealing the key.
            var session = Get(host, "CreationSessionToken");
            var literal = (CompanionRename)Call(host, "Rename", manager.Find(seed.Id), session, label);
            Wait(() => literal.Completed);
            Refresh(id);
            Require(literal.Error == null && Caption(manager.Find(seed.Id)) == label &&
                Caption(before) == label + "1" && Caption(manager.Find(sibling)) == "小白 · aabbcc" &&
                registry.Find(life).Name.StartsWith(label + "1 · ", StringComparison.Ordinal) && chord.Equals(bindings.Get(life)),
                "a literal caption extends only the colliding old profile's display and bound hotkey");
            Require(manager.RequestDeletion(seed.OwnerId, seed.Id), "request deletion of the literal caption");
            Wait(() => manager.Deletions.Single().FilesRemoved);
            Refresh(id);
            Require(Caption(before) == label + "1" && registry.Find(life).Name.StartsWith(label + "1 · ", StringComparison.Ordinal),
                "the cleanup receipt still owns its literal label");
            manager.FinishDeletion(seed.OwnerId, seed.Id);
            Wait(() => manager.IsDeletionComplete(seed.Id));
            Refresh(id);
            Require(Caption(before) == label && registry.Find(life).Name.StartsWith(label + " · ", StringComparison.Ordinal),
                "finished deletion releases the short caption");
            var old = registry.Find(life);
            var recall = registry.Find(prefix + "wormhole");
            // No Pump between acceptance and the lock assertions. A fast disk
            // cannot publish a result here or change which state is exercised.
            var rename = (CompanionRename)Call(host, "Rename", before, session, label);
            Require(!old.CanConfigure && !recall.CanConfigure && !registry.Find(prefix + "fishing").CanConfigure &&
                !bindings.TrySet(life, null, null, out _, out _) && !bindings.TrySet(prefix + "wormhole", chord, null, out _, out _) &&
                !bindings.Busy && chord.Equals(bindings.Get(life)), "rename fences binding edits and clears until receipt");
            Wait(() => rename.Completed);
            var live = manager.Find(id);
            Require(rename.Error == null && live.Name == label && !old.Invoke(HotkeyContext.SinglePlayer) &&
                !recall.CanConfigure, "old callbacks refuse a renamed identity before refresh");
            NativeCompanionPersistenceChecks.VerifyLegacyRename(path, original, live);
            Refresh(id);
            Require(registry.Find(life).CanConfigure && registry.Find(prefix + "wormhole").CanConfigure &&
                registry.Find(life).Name == old.Name && !ReferenceEquals(registry.Find(life), old),
                "unchanged display text cannot keep an old name closure");
            Refresh(Guid.Empty);
            var input = new HotkeyInput();
            var sample = new bool[HotkeyChord.KeyCount];
            input.Update(sample, true); sample[(int)Keys.F19] = true; input.Update(sample, true);
            bindings.Dispatch(input, HotkeyContext.SinglePlayer, true);
            Wait(() => manager.IsSaved(id));
            Require(manager.Find(id).Behavior.HealthRecoveryEnabled != live.Behavior.HealthRecoveryEnabled &&
                manager.Find(sibling).Revision == 7 && chord.Equals(bindings.Get(life)),
                "the original F19 toggles only its GUID with the pane closed");
            var next = (CompanionRename)Call(host, "Rename", manager.Find(id), session, "白猫");
            Wait(() => next.Completed);
            Require(next.Error == null && manager.Find(id).Name == "白猫", "ordinary save retired the raw legacy source");

            var changed = File.ReadAllBytes(other);
            changed[changed.Length - 1] ^= 1;
            File.WriteAllBytes(other, changed);
            var conflict = (CompanionRename)Call(host, "Rename", manager.Find(sibling), session, "外改");
            Wait(() => conflict.Completed);
            Refresh(sibling);
            string otherLife = life.Replace(id.ToString("N"), sibling.ToString("N"));
            Require(conflict.Error != null && manager.RenameLock(sibling) != null &&
                changed.SequenceEqual(File.ReadAllBytes(other)) && !File.Exists(other + ".bak") &&
                !registry.Find(otherLife).CanConfigure && registry.Find(life).CanConfigure,
                "external replacement is preserved and only that profile remains protected");
            Console.WriteLine("PASS v3 filtered preference, exact backup, restart, duplicate-label F19, rename locks and external change.");
        }

        private static void BeforeSave(CompanionProfile profile)
        {
            if (profile.Id != heldProfile) return;
            saveEntered.Set();
            if (!allowSave.Wait(5000)) throw new TimeoutException("Isolated roster save barrier was not released.");
        }
    }
}
