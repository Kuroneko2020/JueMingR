using System;
using System.IO;

namespace JueMingR.TerrariaHost.Companions
{
    // 一次性辅助（Issue #203）：回答"队友为什么不跳、为什么飞"。
    // 每次启动清空，写满 MaxLines 行即停；定位到原因后删除，不进普通构建。
    internal static class CompanionNavTrace
    {
        private const int MaxLines = 6000;
        private static string path;
        private static int lines;

        internal static void Initialize(string gameDirectory)
        {
            try
            {
                var directory = Path.Combine(gameDirectory, "JueMingRData", "logs");
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, "companion-nav-decision.log");
                File.WriteAllText(path,
                    "tick dx dy chase airFrames ownerAir ownerVy supported blocked strideDesc headRoom leaving canLeave move jump drop unstick hook\n");
            }
            catch { path = null; }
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
