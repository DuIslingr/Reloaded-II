using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Reloaded.Mod.Loader.IO;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Launcher.Lib.Interop;
using Reloaded.Mod.Launcher.Lib.Static;
using Reloaded.Mod.Launcher.Lib.Utility;

internal static class ReadinessProbe
{
    public static void Run(string root, string installation, string scenario)
    {
        root = Path.GetFullPath(root);
        installation = Path.GetFullPath(installation);
        var scenarios = new[] { "slow", "failure", "cancel", "exit", "deferred", "legacy-ready", "legacy-loading", "unsupported", "injection-failure", "no-injection", "ui-cancel", "ui-ready", "bootstrap-config", "bootstrap-runtime" };
        if (!scenarios.Contains(scenario)) throw new ArgumentException("Unrecognized scenario: " + scenario);
        if (!File.Exists(Path.Combine(root, ".reloaded-perf-fixture"))) throw new IOException("Not an owned fixture: " + root);
        if (Directory.Exists(Paths.ConfigFolder)) throw new IOException("A Reloaded profile already exists: " + Paths.ConfigFolder);
        var config = IConfig<LoaderConfig>.FromPath(Path.Combine(root, "ReloadedII.json"));
        var shim = scenario is "deferred" or "legacy-ready" or "legacy-loading" or "unsupported";
        config.LoaderPath64 = Path.Combine(installation, shim ? "state-fixture" : "loader", "Reloaded.Mod.Loader.dll");
        // Bootstrapper failures before the managed loader starts: a missing loader fails during DLL setup;
        // a runtime config naming an absent framework fails on the bootstrapper's loading thread.
        if (scenario == "bootstrap-config") config.LoaderPath64 = Path.Combine(root, "missing-loader", "Reloaded.Mod.Loader.dll");
        if (scenario == "bootstrap-runtime")
        {
            var broken = Path.Combine(root, "broken-loader");
            CopyDirectory(Path.Combine(installation, "loader"), broken);
            var runtimeConfig = Path.Combine(broken, "Reloaded.Mod.Loader.runtimeconfig.json");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(runtimeConfig))!;
            foreach (var framework in json["runtimeOptions"]!["frameworks"]!.AsArray()) framework!["version"] = "99.0.0";
            json["runtimeOptions"]!["rollForward"] = "Disable";
            File.WriteAllText(runtimeConfig, json.ToJsonString());
            config.LoaderPath64 = Path.Combine(broken, "Reloaded.Mod.Loader.dll");
        }
        config.Bootstrapper64Path = scenario == "injection-failure" ? Path.Combine(root, "missing-bootstrapper.dll") :
            Path.Combine(installation, "official", "Loader", "X64", "Bootstrapper", "Reloaded.Mod.Loader.Bootstrapper.dll");
        config.ShowConsole = false;
        config.LoaderSetupTimeout = scenario == "slow" ? 30_000 : 100;
        var nativeName = "ReloadedReadiness-" + Guid.NewGuid().ToString("N");
        var native = Path.Combine(root, nativeName + ".exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "HelloWorld64.exe"), native);
        foreach (var dll in Directory.GetFiles(Path.Combine(installation, "app-local-vc"), "*.dll"))
            File.Copy(dll, Path.Combine(root, Path.GetFileName(dll)));
        var slow = Path.Combine(root, "Mods", "slow");
        Directory.CreateDirectory(slow);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "PerfFixture.Slow.dll"), Path.Combine(slow, "PerfFixture.Slow.dll"));
        IConfig<ModConfig>.ToPath(new ModConfig { ModId = "synthetic.slow", ModDll = "PerfFixture.Slow.dll", CanUnload = false, HasExports = false }, Path.Combine(slow, ModConfig.ConfigFileName));
        IConfig<ApplicationConfig>.ToPath(new ApplicationConfig("synthetic.app", "Owned readiness fixture", native,
            new[] { "reloaded.sharedlib.hooks", "synthetic.slow" }, root), Path.Combine(root, "Apps", "synthetic", "AppConfig.json"));
        Directory.CreateDirectory(Paths.ConfigFolder);
        File.WriteAllText(Path.Combine(Paths.ConfigFolder, ".reloaded-perf-owned"), root);
        IConfig<LoaderConfig>.ToPath(config, Paths.LoaderConfigPath);
        Environment.SetEnvironmentVariable("RELOADED_PERF_SLOW_ROOT", root);
        Environment.SetEnvironmentVariable("RELOADED_PERF_SLOW_MODE", scenario);
        if (scenario == "ui-ready") Environment.SetEnvironmentVariable("RELOADED_PERF_SLOW_DELAY_MS", "1200");
        Environment.SetEnvironmentVariable("RELOADED_READINESS_OUTCOME", scenario);
        Resources.Init(new NameResources());
        using var cancel = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var slowNotice = 0;
        double noticeAtMs = 0;
        var progress = new ProgressSink(value =>
        {
            if (value.IsTakingLonger && Interlocked.CompareExchange(ref slowNotice, 1, 0) == 0)
                noticeAtMs = clock.Elapsed.TotalMilliseconds;
        });
        Exception? error = null;
        Process? target = null;
        bool suspended = false, thresholdSuspended = false, prematureExit = false, cancellationRequested = false;
        bool launchCompleted = false, timedOut = false;
        var bootstrapperDialogs = new List<object>();
        var launcher = ApplicationLauncher.FromLocationAndArguments(native, "", root);
        var ui = scenario.StartsWith("ui-");
        ReadinessUiProbe.Result? uiResult = null;
        var task = Task.Run(() =>
        {
            if (ui) uiResult = ReadinessUiProbe.Run(launcher, root, scenario == "ui-cancel", progress);
            else launcher.Start(scenario != "no-injection", cancel.Token, progress);
        });
        try
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(65))
            {
                target ??= Process.GetProcessesByName(nativeName).SingleOrDefault();
                if (target != null && !target.HasExited)
                {
                    try
                    {
                        target.Refresh();
                        var thread = target.Threads.Cast<ProcessThread>().OrderBy(t => t.StartTime).FirstOrDefault();
                        var paused = thread?.ThreadState == System.Diagnostics.ThreadState.Wait && thread.WaitReason == ThreadWaitReason.Suspended;
                        suspended |= paused;
                        if (scenario == "slow" && clock.ElapsedMilliseconds >= 30_200 && !File.Exists(Path.Combine(root, "slow-complete.txt")))
                            thresholdSuspended |= paused;
                    }
                    // Individual threads can disappear before the process becomes signalled.
                    // The slow-start assertion still requires a positive suspended observation.
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
                if (scenario == "slow" && target?.HasExited == true && !File.Exists(Path.Combine(root, "slow-complete.txt"))) prematureExit = true;
                if (!cancellationRequested && (scenario is "cancel" or "legacy-loading") && clock.ElapsedMilliseconds > 500 &&
                    (shim || File.Exists(Path.Combine(root, "slow-start.txt"))))
                {
                    cancellationRequested = true;
                    cancel.Cancel();
                }
                if (target != null && scenario.StartsWith("bootstrap-"))
                    DismissBootstrapperDialogs(target.Id, clock, bootstrapperDialogs);
                if (task.IsCompleted) break;
                Thread.Sleep(16);
            }
            if (!task.IsCompleted)
            {
                // Record the hang as a failed case instead of aborting the remaining cases.
                timedOut = true;
                cancel.Cancel();
                if (target != null && !target.HasExited) { target.Kill(); target.WaitForExit(5000); }
                try { task.Wait(10000); } catch (AggregateException) { } // The cancelled launch is expected to fault.
            }
            if (!timedOut)
            {
                try { task.GetAwaiter().GetResult(); launchCompleted = true; }
                catch (Exception e) { error = e; }
            }
            if (target != null && !target.HasExited) target.WaitForExit(5000);
            var complete = File.Exists(Path.Combine(root, "slow-complete.txt"));
            var expectedFailure = scenario is "failure" or "exit" or "unsupported" or "injection-failure" or "bootstrap-config" or "bootstrap-runtime";
            var expectedCancel = scenario is "cancel" or "legacy-loading";
            var passed = expectedFailure ? error != null && error is not OperationCanceledException :
                expectedCancel ? error is OperationCanceledException : launchCompleted;
            passed &= !timedOut;
            // The launcher must report the bootstrapper's own error, not a generic exit or a hang.
            var expectedText = scenario == "bootstrap-config" ? "Loader DLL has not been found" :
                scenario == "bootstrap-runtime" ? "Failed to load .NET Core Runtime" : null;
            if (expectedText != null) passed &= error?.Message.Contains(expectedText) == true;
            // These failures come from the slow mod, so it must have started; otherwise the launch failed for another reason.
            if (scenario is "failure" or "exit")
                passed &= File.Exists(Path.Combine(root, "slow-start.txt"));
            if (scenario == "slow") passed &= complete && thresholdSuspended && slowNotice == 1 && !prematureExit;
            if (scenario == "deferred") passed &= File.Exists(Path.Combine(root, "deferred-published.txt"));
            if (ui) passed &= uiResult is { Rendered: true, NoticeObserved: true } && uiResult.Succeeded == (scenario == "ui-ready");
            Console.WriteLine("RELOADED_READINESS_RESULT:" + JsonSerializer.Serialize(new
            {
                scenario, passed, launchCompleted, slowCompleted = complete, suspendedObserved = suspended,
                suspendedPastNoticeThreshold = thresholdSuspended, prematureExit, cancellationRequested,
                noticeShown = slowNotice == 1, noticeAtMs, elapsedMs = clock.Elapsed.TotalMilliseconds,
                errorType = error?.GetType().Name, errorMessage = error?.Message, uiResult,
                targetExited = target == null || target.HasExited, timedOut, bootstrapperDialogs
            }));
        }
        finally
        {
            cancel.Cancel();
            if (target != null) { if (!target.HasExited) { target.Kill(); target.WaitForExit(5000); } target.Dispose(); }
            try { task.Wait(5000); } catch { }
            var marker = Path.Combine(Paths.ConfigFolder, ".reloaded-perf-owned");
            if (File.Exists(marker) && File.ReadAllText(marker) == root) Directory.Delete(Paths.ConfigFolder, true);
        }
    }
    private static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(source, destination));
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, destination));
    }

    /// <summary>Closes the bootstrapper's error box in the owned target only, recording each one.</summary>
    private static void DismissBootstrapperDialogs(int targetId, Stopwatch clock, List<object> seen)
    {
        foreach (var title in new[] { "[Bootstrapper] Failed to Prepare Reloaded-II Loading", "[Bootstrapper] Failed to Load Reloaded-II" })
        {
            var window = FindWindowW(null, title);
            if (window == IntPtr.Zero) continue;
            GetWindowThreadProcessId(window, out var owner);
            if (owner != targetId) continue;
            seen.Add(new { atMs = clock.Elapsed.TotalMilliseconds, title });
            PostMessageW(window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? className, string windowName);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private sealed class ProgressSink(Action<LoaderInitializationProgress> report) : IProgress<LoaderInitializationProgress>
    {
        public void Report(LoaderInitializationProgress value) => report(value);
    }
}
