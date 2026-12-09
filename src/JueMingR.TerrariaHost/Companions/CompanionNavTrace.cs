using System;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    // 一次性辅助（Issue #203）：定位真实基地地形下"原地徘徊"的原因。
    // 默认关闭：只有存在标记文件 JueMingRData/logs/nav-trace.on（或设置环境变量 JUEMINGR_NAV_TRACE）才写盘；
    // 每次启动清空，写满 MaxLines 即停。定位后删除，不进普通构建。
    internal static class CompanionNavTrace
    {
        private const int MaxLines = 8000;
        private static string path;
        private static int lines;

        internal static void Initialize(string gameDirectory)
        {
            try
            {
                var directory = Path.Combine(gameDirectory, "JueMingRData", "logs");
                bool enabled = Environment.GetEnvironmentVariable("JUEMINGR_NAV_TRACE") != null ||
                    File.Exists(Path.Combine(directory, "nav-trace.on"));
                if (!enabled) return;
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, "companion-nav-decision.log");
                File.WriteAllText(path,
                    "tick dx dy chase airFrames ownerAir ownerVy supported blocked edgeAhead safetyBlocked route routeIdx routeCount tx ty move jump drop unstick hook awaiting\n");
            }
            catch { path = null; }
        }

        internal static void Disable() { path = null; }

        // 卡住时把周围地形打印成字符地图：. 空 # 实心 = 平台 / \ 斜坡 h 半砖 D 门 ~ 液体 @ 队友 O 主人。
        internal static void DumpTerrain(Player body, Vector2 goal, uint tick)
        {
            if (path == null) return;
            try
            {
                int cx = (int)(body.Center.X / 16f), cy = (int)(body.Center.Y / 16f);
                int gx = (int)(goal.X / 16f), gy = (int)((goal.Y - body.height) / 16f);
                Record($"MAP tick={tick} body=({cx},{cy}) goal=({gx},{gy})");
                for (int y = cy - 16; y <= cy + 16; y++)
                {
                    var line = new System.Text.StringBuilder("MAP ");
                    for (int x = cx - 26; x <= cx + 26; x++)
                    {
                        char mark = '.';
                        if (x == cx && y == cy) mark = '@';
                        else if (x == gx && y == gy) mark = 'O';
                        else if (Main.tile != null && x >= 0 && y >= 0 && x < Main.maxTilesX && y < Main.maxTilesY && Main.tile[x, y] != null)
                        {
                            Tile tile = Main.tile[x, y];
                            if (tile.liquid > 0) mark = '~';
                            else if (!tile.active()) mark = '.';
                            else if (Main.tileSolidTop[tile.type]) mark = '=';
                            else if (tile.slope() != 0) mark = tile.slope() == 1 || tile.slope() == 2 ? '/' : '\\';
                            else if (tile.halfBrick()) mark = 'h';
                            else if (tile.type == TileID.OpenDoor || tile.type == TileID.ClosedDoor) mark = 'D';
                            else mark = Main.tileSolid[tile.type] ? '#' : '+';
                        }
                        line.Append(mark);
                    }
                    Record(line.ToString());
                }
            }
            catch { Disable(); }
        }

        internal static void Record(string line)
        {
            if (path == null || lines >= MaxLines) return;
            try
            {
                lines++;
                File.AppendAllText(path, line + "\n");
            }
            catch { path = null; }
        }
    }
}
