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
        var scenarios = new[] { "slow", "failure", "cancel", "exit", "deferred", "legacy-ready", "legacy-loading", "unsupported", "injection-failure", "no-injection", "ui-cancel", "ui-ready" };
        if (!scenarios.Contains(scenario) || !File.Exists(Path.Combine(root, ".reloaded-perf-fixture")) || Directory.Exists(Paths.ConfigFolder))
            throw new IOException("Requires an owned fixture, a recognized scenario and an absent Reloaded profile.");
        var config = IConfig<LoaderConfig>.FromPath(Path.Combine(root, "ReloadedII.json"));
        var shim = scenario is "deferred" or "legacy-ready" or "legacy-loading" or "unsupported";
        config.LoaderPath64 = Path.Combine(installation, shim ? "state-fixture" : "loader", "Reloaded.Mod.Loader.dll");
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
        bool launchCompleted = false;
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
                if (task.IsCompleted) break;
                Thread.Sleep(16);
            }
            if (!task.IsCompleted) { cancel.Cancel(); throw new TimeoutException("Owned launch did not reach an outcome."); }
            try { task.GetAwaiter().GetResult(); launchCompleted = true; }
            catch (Exception e) { error = e; }
            if (target != null && !target.HasExited) target.WaitForExit(5000);
            var complete = File.Exists(Path.Combine(root, "slow-complete.txt"));
            var expectedFailure = scenario is "failure" or "exit" or "unsupported" or "injection-failure";
            var expectedCancel = scenario is "cancel" or "legacy-loading";
            var passed = expectedFailure ? error != null && error is not OperationCanceledException :
                expectedCancel ? error is OperationCanceledException : launchCompleted;
            if (scenario == "slow") passed &= complete && thresholdSuspended && slowNotice == 1 && !prematureExit;
            if (scenario == "deferred") passed &= File.Exists(Path.Combine(root, "deferred-published.txt"));
            if (ui) passed &= uiResult is { Rendered: true, NoticeObserved: true } && uiResult.Succeeded == (scenario == "ui-ready");
            Console.WriteLine("RELOADED_READINESS_RESULT:" + JsonSerializer.Serialize(new
            {
                scenario, passed, launchCompleted, slowCompleted = complete, suspendedObserved = suspended,
                suspendedPastNoticeThreshold = thresholdSuspended, prematureExit, cancellationRequested,
                noticeShown = slowNotice == 1, noticeAtMs, elapsedMs = clock.Elapsed.TotalMilliseconds,
                errorType = error?.GetType().Name, errorMessage = error?.Message, uiResult,
                targetExited = target == null || target.HasExited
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
    private sealed class ProgressSink(Action<LoaderInitializationProgress> report) : IProgress<LoaderInitializationProgress>
    {
        public void Report(LoaderInitializationProgress value) => report(value);
    }
}
