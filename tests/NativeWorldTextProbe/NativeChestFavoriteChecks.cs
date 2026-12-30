using System;
using HarmonyLib;
using JueMingR.Features.ChestFavorites;
using Terraria;
using Terraria.IO;
using static NativeWorldTextProbe.NativeInformationChecks;

namespace NativeWorldTextProbe
{
    internal static class NativeChestFavoriteChecks
    {
        private static Type Slots(object context) => context.GetType().Assembly.GetType(
            "JueMingR.TerrariaHost.ChestFavorites.FavoriteSlots", true);
        private static object Owner(object context) => AccessTools.Property(Slots(context), "Owner").GetValue(null);
        private static object View(object context, Chest chest) => AccessTools.Method(Slots(context), "For", new[] { typeof(Chest) })
            .Invoke(null, new object[] { chest });
        private static bool Mark(object context, Chest chest, int slot) => (bool)Call(View(context, chest), "IsMarked", slot);

        // Exercise the real preference worker in the composition fixture's
        // isolated root. Pump just this feature, not unrelated item automation.
        internal static void Enabled(object context, bool enabled)
        {
            var host = Owner(context);
            Require(host != null, "chest favorite host is part of the real composition");
            Require(GetOptional(host, "SetupError") == null, "chest favorite patches installed: " + GetOptional(host, "SetupError"));
            if (!(bool)Get(host, "session")) Call(context, "UpdateRuntime");
            NativeQuickItemChecks.Until(() => { Call(host, "Update", 0UL); return (bool)Get(host, "ControlsEnabled"); });
            Call(host, "SetEnabled", enabled);
            NativeQuickItemChecks.Until(() => { Call(host, "Update", 0UL); return (bool)Get(host, "ControlsEnabled"); });
            Require((bool)Get(host, "Active") == enabled, "chest favorite preference commits before publication");
        }

        internal static void Ready(object context, Chest chest)
        {
            var host = Owner(context);
            NativeQuickItemChecks.Until(() => { Call(host, "Update", 0UL); return (bool)Get(View(context, chest), "Ready"); });
        }

        internal static void Toggle(object context, Item[] items, int slot)
        {
            Require((bool)AccessTools.Method(Slots(context), "TryToggle").Invoke(null, new object[] { items, slot }),
                "actual opened favorite slot toggled " + slot);
        }

        internal static void Run(object context)
        {
            var player = Main.LocalPlayer;
            var priorFile = Main.ActivePlayerFileData;
            var priorWorld = Main.ActiveWorldFileData;
            var priorChest = Main.chest[15];
            int opened = player.chest;
            var priorBank = player.bank.item[0];
            var first = new PlayerFileData("favorite-1.plr", false) { Player = player };
            var second = new PlayerFileData("favorite-2.plr", false) { Player = player };
            var world = new WorldFileData("favorite.wld", false) { UniqueId = Guid.NewGuid() };
            var chest = Chest.CreateOutOfArray(15, 48, 42, 200);
            chest.FillWithEmptyInstances();
            Main.chest[15] = chest;
            Main.ActiveWorldFileData = world;
            Main.ActivePlayerFileData = first;
            try
            {
                Enabled(context, true);
                Ready(context, chest);
                Ready(context, player.bank);
                player.chest = 15;
                Toggle(context, chest.item, 199);
                Toggle(context, chest.item, 75);
                Toggle(context, chest.item, 75);
                Require(Mark(context, chest, 199) && !Mark(context, chest, 75) && !Mark(context, chest, 200),
                    "real empty slot beyond 64 stays marked independently of a cancelled second mark");
                var host = Owner(context);
                for (int tick = 0; tick < 120; tick++) Call(host, "Update", (ulong)tick);
                Require((long)Get(Get(host, "world"), "Writes") == 1, "a burst coalesces and stable frames never resubmit");

                player.chest = -2;
                player.bank.item[0] = new Item();
                player.bank.item[0].SetDefaults(73);
                Toggle(context, player.bank.item, 0);
                player.bank.item[0] = new Item();
                Enabled(context, false);
                Require(!Mark(context, chest, 199) && !Mark(context, player.bank, 0), "off releases both layouts");
                Enabled(context, true);
                Ready(context, chest);
                Ready(context, player.bank);
                Require(Mark(context, chest, 199) && (int)Call(View(context, player.bank), "CoinType", 0) == 73,
                    "actual files restore empty world slot and depleted bank coin memory");

                Main.ActivePlayerFileData = second;
                Ready(context, player.bank);
                Require(!Mark(context, player.bank, 0) && Mark(context, chest, 199), "same world, separate bank ownership");
                Main.ActivePlayerFileData = first;
                Main.ActiveWorldFileData = new WorldFileData("other.wld", false) { UniqueId = Guid.NewGuid() };
                Ready(context, chest);
                Ready(context, player.bank);
                Require(!Mark(context, chest, 199) && Mark(context, player.bank, 0), "same bank, separate world ownership");
                Toggle(context, player.bank.item, 0);
                Main.ActiveWorldFileData = world;
                Ready(context, chest);
                player.chest = 15;
                Require(Mark(context, chest, 199), "returning to the original world reads its own layout");
                Toggle(context, chest.item, 199);
                NativeChestFavoriteInputChecks.Run(context, chest);

                var codec = new FavoriteLayoutCodec(world.UniqueId.ToString("N"), false);
                var bytes = codec.Encode(new FavoriteLayout(false).With(FavoriteLayout.Origin(48, 42), 199, true, 0));
                bytes[bytes.Length - 1] ^= 1;
                bool rejected = false;
                try { codec.Decode(bytes); }
                catch (JueMingR.Platform.Settings.PreferenceFormatException) { rejected = true; }
                Require(rejected, "damaged layout is never accepted as empty");
                Console.WriteLine("PASS chest favorites: switch, isolated world and character readback, 200 slots, coalescing, corrupt data");
            }
            finally
            {
                player.chest = opened;
                player.bank.item[0] = priorBank;
                Main.chest[15] = priorChest;
                Main.ActivePlayerFileData = priorFile;
                Main.ActiveWorldFileData = priorWorld;
                Enabled(context, false);
            }
        }
    }
}
