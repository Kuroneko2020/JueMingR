using System;
using System.IO;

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
