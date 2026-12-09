using System;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace JueMingR.TerrariaHost.Companions
{
    // 一次性辅助（Issue #203）：全量逐帧诊断，定位真实基地里的徘徊。
    // 默认关闭：只有存在标记文件 JueMingRData/logs/nav-trace.on（或环境变量 JUEMINGR_NAV_TRACE）才写盘；
    // 每次启动清空，写满上限即停。定位后删除，不进普通构建。临时版不控制性能。
    internal static class CompanionNavTrace
    {
        private const int MaxLines = 400000;
        private const int MaxTerrainLines = 400000;
        private static string path, terrainPath;
        private static int lines, terrainLines;

        internal const string FrameHeader =
            "tick branch bodyX bodyY vx vy supported goalX goalY dx dy chase airFrames ownerAir ownerVy " +
            "blocked edgeAhead safety route routeIdx routeCount tx ty reached exhausted " +
            "move jump drop vertical activation sequence L R U D J dash unstick hook awaiting stuck stall " +
            "searched found nodes predictions";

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
                terrainPath = Path.Combine(directory, "companion-nav-terrain.log");
                File.WriteAllText(path, FrameHeader + "\n");
                File.WriteAllText(terrainPath, "# 地形快照：. 空 # 实心 = 平台 / \\ 斜坡 h 半砖 D 门 ~ 液体 + 非实心装饰 @ 队友 O 主人\n");
            }
            catch { path = null; terrainPath = null; }
        }

        internal static bool Enabled => path != null;

        internal static void Disable() { path = null; terrainPath = null; }

        internal static void Record(string line)
        {
            if (path == null || lines >= MaxLines) return;
            try { lines++; File.AppendAllText(path, line + "\n"); }
            catch { Disable(); }
        }

        // 周围地形字符地图：. 空 # 实心 = 平台 / \ 斜坡 h 半砖 D 门 ~ 液体 + 非实心装饰 @ 队友 O 主人。
        internal static void DumpTerrain(Player body, Vector2 goal, uint tick, string reason)
        {
            if (terrainPath == null || terrainLines >= MaxTerrainLines) return;
            try
            {
                int cx = (int)(body.Center.X / 16f), cy = (int)(body.Center.Y / 16f);
                int gx = (int)(goal.X / 16f), gy = (int)((goal.Y - body.height) / 16f);
                var block = new StringBuilder();
                block.Append("MAP tick=").Append(tick).Append(" reason=").Append(reason)
                    .Append(" body=(").Append(cx).Append(',').Append(cy).Append(") goal=(").Append(gx).Append(',').Append(gy).Append(")\n");
                for (int y = cy - 18; y <= cy + 18; y++)
                {
                    block.Append("MAP ");
                    for (int x = cx - 30; x <= cx + 30; x++)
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
                        block.Append(mark);
                    }
                    block.Append('\n');
                }
                terrainLines += 38;
                File.AppendAllText(terrainPath, block.ToString());
            }
            catch { Disable(); }
        }
    }
}
