using System;
using System.IO;
using JueMingR.Infrastructure.Storage;
using JueMingR.Platform.Persistence;
using Microsoft.Xna.Framework;
using Terraria;

namespace JueMingR.TerrariaHost.Companions
{
    // One game-thread owner shared by this client's companions. Workers keep
    // only the immutable map captured with their request, never native state.
    internal static class CompanionZones
    {
        private static readonly CompanionZoneMap unavailable = CompanionZoneMap.Empty(0, 0);
        private static CompanionZoneMap current = unavailable;
        private static DocumentWorker<CompanionZoneMap> worker, retiring;
        private static object file, socket;
        private static Guid id;
        private static int width, height;
        private static bool multiplayer, singlePlayerForbid, locked;
        private static long revision, command;
        // Shortcut feedback must follow the same accepted write as the
        // published map. World retirement invalidates even a late success.
        internal static long AcceptedCommand => command;
        internal static long CompletedCommand { get; private set; }
        internal static CompanionZoneMap Current => current;
        internal static bool Saving { get; private set; }
        internal static string Error { get; private set; } = "正在确认世界。";

        internal static Color DefaultTint(ZoneKind kind) =>
            kind == ZoneKind.Build ? new Color(255, 207, 49, 145) :
            kind == ZoneKind.Interact ? new Color(48, 190, 255, 149) : new Color(255, 85, 85, 151);

        internal static void End()
        {
            CompanionPendingSteps.End();
            command++;
            CompletedCommand = 0;
            if (worker != null)
            {
                // Keep a single draining lease. A rapid reconnect cannot read
                // the same document ahead of the previous accepted write.
                worker.BeginStop();
                retiring = worker;
                worker = null;
            }
            current = unavailable;
            file = socket = null;
            Saving = locked = false;
            Error = "正在确认世界。";
        }

        internal static void Stop()
        {
            worker?.Stop(1500);
            retiring?.Stop(1500);
        }

        private static bool Matches() => !Main.gameMenu && file != null &&
            ReferenceEquals(file, Main.ActiveWorldFileData) && id == Main.ActiveWorldFileData.UniqueId &&
            width == Main.maxTilesX && height == Main.maxTilesY &&
            (multiplayer ? Main.netMode == 1 && Netplay.Connection?.State == 10 &&
                ReferenceEquals(socket, Netplay.Connection.Socket) : Main.netMode == 0);

        internal static void Pump(string gameDirectory)
        {
            if (worker != null && !Matches()) End();
            if (worker == null)
            {
                if (retiring != null && !retiring.IsFinished) return;
                retiring = null;
                var world = Main.ActiveWorldFileData;
                if (Main.gameMenu || world == null || Main.tile == null || world.UniqueId == Guid.Empty ||
                    Main.maxTilesX <= 0 || Main.maxTilesY <= 0 || Main.maxTilesX > 8400 || Main.maxTilesY > 2400 ||
                    Main.netMode != 0 && (Main.netMode != 1 || Netplay.Connection?.State != 10 || Netplay.Connection.Socket == null))
                    return;
                multiplayer = Main.netMode == 1;
                socket = multiplayer ? Netplay.Connection.Socket : null;
                file = world;
                Guid key = id = world.UniqueId;
                int w = width = Main.maxTilesX, h = height = Main.maxTilesY;
                string path = Path.Combine(gameDirectory, "JueMingRData", "companions", "zones", key.ToString("N") + ".bin");
                worker = new DocumentWorker<CompanionZoneMap>(
                    new AtomicFileDocument(path, CompanionZoneMap.MaximumBytes, true),
                    bytes => CompanionZoneMap.Decode(bytes, key, w, h), map => map.Encode(key), CompanionZoneMap.Empty(w, h));
                Error = "正在读取禁区。";
            }

            if (current.Ready && !Saving || locked || !worker.TryTake(out var result)) return;
            ApplyReceipt(result);
        }

        private static void ApplyReceipt(DocumentResult<CompanionZoneMap> result)
        {
            Saving = false;
            CompletedCommand = result.CommandId;
            if (!result.Success)
            {
                locked = result.CommandId == 0 || result.IsProtected || result.CommitUnconfirmed;
                // A replace may have committed before its verification failed.
                // Invalidate the route, draft and every consumer of permissions
                // until a fresh world lease reads the authoritative document.
                // A retryable pre-commit failure keeps the last published map.
                if (locked) current = unavailable;
                Error = result.CommandId == 0 ? "无法读取禁区，请检查文件后重新进入世界。" :
                    locked ? "禁区保存未确认，请重新进入世界核对。" : "保存失败，仍按原规则行动。请重试。";
                return;
            }

            // Network permission is never serialized. A multiplayer save must
            // preserve the single-player choice even when both use one UUID.
            var value = result.Value;
            singlePlayerForbid = value.ForbidBuild;
            bool forbid = multiplayer ? !current.Ready || current.ForbidBuild : singlePlayerForbid;
            if (result.CommandId == 0 || value.Revision != current.Revision || forbid != current.ForbidBuild) revision++;
            current = value.With(revision, forbid, value.Visible);
            Error = "";
        }

        internal static bool CanEdit => current.Ready && !Saving && !locked && Matches();
        internal static CompanionZoneDraft BeginEdit() => CanEdit ? new CompanionZoneDraft(current) : null;
        internal static void TooFragmented() { Error = "禁区分片过多，请简化后再试。"; }

        private static bool Submit(CompanionZoneMap value)
        {
            if (!CanEdit) return false;
            if (multiplayer) value = value.With(value.Revision, singlePlayerForbid, value.Visible);
            if (!worker.TrySubmit(command + 1, value)) return false;
            command++;
            Saving = true;
            Error = "正在保存禁区。";
            return true;
        }

        internal static bool Confirm(CompanionZoneDraft draft) =>
            draft != null && draft.Valid && !draft.Holding &&
            Submit(draft.Map.With(ReferenceEquals(current, draft.Map) ? revision : revision + 1,
                current.ForbidBuild, draft.VisibleOnCommit));

        internal static bool SetForbidBuild(bool value)
        {
            if (!CanEdit) return false;
            if (!multiplayer) return Submit(current.With(revision, value, current.Visible));
            current = current.With(++revision, value, current.Visible);
            CompletedCommand = ++command;
            Error = "";
            return true;
        }

        internal static bool SetVisible(ZoneKind visible) =>
            (visible & ~ZoneKind.All) == 0 && Submit(current.With(revision, current.ForbidBuild, visible));

        internal static bool SetTint(ZoneKind kind, Color color) =>
            (kind == ZoneKind.Build || kind == ZoneKind.Interact || kind == ZoneKind.Move) &&
            Submit(current.With(revision, current.ForbidBuild, current.Visible, kind, color));
    }
}
