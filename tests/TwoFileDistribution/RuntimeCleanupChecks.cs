using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using JueMingR.Setup;

// Independent v1 fixtures are metadata only. They are never executed.
internal static class RuntimeCleanupChecks
{
    private static readonly string[] Names = { "0Harmony.dll", "Harmony-2.4.2-LICENSE.txt", "JueMingR.Features.dll",
        "JueMingR.Infrastructure.dll", "JueMingR.Platform.dll", "JueMingR.PredictionWorker.exe", "JueMingR.PredictionWorker.exe.config",
        "JueMingR.TerrariaHost.dll", "THIRD-PARTY-NOTICES.md", "phase-0-s-runtime.manifest" };

    private static SetupPayload Make(string root, SetupPayload source, byte tag)
    {
        byte[] index = Encoding.UTF8.GetBytes("schemaVersion=1\n" + string.Concat(Names.Select(n => n + "|1|" + SetupPayload.Hash(new[] { tag }) + "\n")));
        string id = SetupPayload.Hash(index).ToLowerInvariant();
        byte[] config = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(source.Config).Replace(source.PayloadId, id));
        var builder = AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("JueMingR"), AssemblyBuilderAccess.Save, root);
        var module = builder.DefineDynamicModule("Fixture", "fixture.dll");
        module.DefineManifestResource("JueMingR.Bundle.index", new MemoryStream(index), ResourceAttributes.Public);
        module.DefineManifestResource("JueMingR.Bundle.config", new MemoryStream(config), ResourceAttributes.Public);
        builder.Save("fixture.dll");
        byte[] dll = File.ReadAllBytes(Path.Combine(root, "fixture.dll"));
        return new SetupPayload { PayloadId = id, Config = config, Dll = dll, Version = "payload-" + id,
            ConfigHash = SetupPayload.Hash(config), DllHash = SetupPayload.Hash(dll) };
    }

    private static string Place(string root, SetupPayload bundle, byte tag, bool pair = true)
    {
        if (pair)
        {
            File.WriteAllBytes(Path.Combine(root,"JueMingR.dll"), bundle.Dll);
            File.WriteAllBytes(Path.Combine(root,"Terraria.exe.config"), bundle.Config);
        }
        string folder = Directory.CreateDirectory(Path.Combine(root, "JueMingR.Runtime", bundle.PayloadId)).FullName;
        foreach (var name in Names) File.WriteAllBytes(Path.Combine(folder, name), new[] { tag });
        return folder;
    }

    internal static void Run(Func<string,string> fresh, Action<bool,string> check, SetupPayload actual)
    {
        var a = Make(fresh("make-a"), actual, 1);
        var b = Make(fresh("make-b"), actual, 2);
        var service = new InstallService(() => actual, null);
        var target = fresh("a-b-c");
        string first = Place(target, a, 1);
        var toB = new InstallService(() => b, null).Execute("install", target);
        string detail = SetupResultPresentation.Details(toB, target);
        check(toB.exitCode == 0 && !Directory.Exists(first) && detail.Contains(a.PayloadId) && detail.Contains("10 个文件，共 10 字节"),
            "same-version-different-id-without-receipt " + (Directory.Exists(first) ? detail : ""));
        string second = Place(target, b, 2, false);
        Place(target, a, 1, false); // Independent self-consistency without a remaining original pair.
        string current = Directory.CreateDirectory(Path.Combine(target, "JueMingR.Runtime", actual.PayloadId.ToUpperInvariant())).FullName;
        string sentinel = Path.Combine(current, Names[0]);
        File.WriteAllText(sentinel, "current");
        File.WriteAllText(Path.Combine(second,"phase-0-s-evidence.log"), "log");
        Directory.CreateDirectory(Path.Combine(second,"unknown"));
        File.WriteAllText(Path.Combine(second,"unknown","data"), "keep");
        File.Delete(Path.Combine(second,Names[1]));
        File.WriteAllText(Path.Combine(second,Names[2]), "edited");
        var toC = service.Execute("install", target);
        check(toC.exitCode == 0 && SetupResultPresentation.Summary(toC).Contains("保留") &&
            toC.completed.Any(s => s.Contains("8 个文件，共 8 字节")) && Directory.GetFiles(second).Length == 2 &&
            File.ReadAllText(Path.Combine(second,Names[2])) == "edited" && File.ReadAllText(Path.Combine(second,"phase-0-s-evidence.log")) == "log" &&
            File.ReadAllText(Path.Combine(second,"unknown","data")) == "keep" && Directory.GetFiles(first).Length == 10 &&
            File.ReadAllText(sentinel) == "current", "update-retains-log-edits-nested-content-orphan-and-current");
        var again = service.Execute("install",target);
        check(again.exitCode == 0 && !again.completed.Any(s => s.Contains("旧组件")) && File.ReadAllText(sentinel) == "current", "same-id-no-recount");

        foreach (string step in new[] { "replace-config", "write-receipt", "verify-runtime-binding", "remove-runtime-member" })
        {
            string root = fresh("interrupt-" + step);
            string dir = Place(root, a, 1);
            int deletes = 0;
            var interrupted = new InstallService(() => actual, name =>
            {
                if (name != step) return;
                if (name == "verify-runtime-binding") File.WriteAllText(Path.Combine(root,"Terraria.exe.config"), "replacement");
                else if (name != "remove-runtime-member" || ++deletes == 3) throw new IOException("fixture");
            }).Execute("install",root);
            bool optional = step == "remove-runtime-member";
            check(interrupted.status == (optional ? "success" : "partial") && Directory.GetFiles(dir).Length == (optional ? 8 : 10) &&
                (!optional || (interrupted.retained.Any(s => s.Contains("fixture")) && interrupted.completed.Any(s => s.Contains("2 个文件，共 2 字节")))),
                "precise-cleanup-interruption-" + step);
            check(service.Execute("install", root).exitCode == 0 && Directory.GetFiles(dir).Length == (optional ? 8 : 10), "safe-retry-" + step);
        }

        string locked = fresh("locked-expansion");
        string folder = Place(locked, a, 1);
        using (File.Open(Path.Combine(folder, Names.Last()), FileMode.Open, FileAccess.Read, FileShare.None))
            check(service.Execute("install", locked).exitCode == 0 && Directory.GetFiles(folder).Length == 10, "preflight-lock-preserves-batch");

        string mismatch = fresh("mismatch-expansion");
        string keep = Place(mismatch, b, 2);
        File.WriteAllBytes(Path.Combine(mismatch, "Terraria.exe.config"), a.Config);
        check(service.Execute("install", mismatch).exitCode == 0 && Directory.GetFiles(keep).Length == 10, "unpaired-index-cannot-own-folder");

        string race = fresh("rename-race");
        string leased = Place(race, a, 1);
        bool held = false;
        var result = new InstallService(() => actual, name =>
        {
            if (name != "verify-runtime-binding") return;
            try { Directory.Move(leased, leased + ".moved"); }
            catch (IOException) { held = true; }
            catch (UnauthorizedAccessException) { held = true; }
        }).Execute("install",race);
        check(result.exitCode == 0 && held && !Directory.Exists(leased), "prechecked-directory-identity-pinned");

        // Hand off two metadata fixtures to the isolated, standalone Setup CLI.
        Place(fresh("cli-update"), b, 2);
        Place(fresh("cli-link"), a, 1);
    }
}
