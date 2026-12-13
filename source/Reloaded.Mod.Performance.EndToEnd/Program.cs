using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text.Json;
using Reloaded.Mod.Loader.IO;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Launcher.Lib.Interop;
using Reloaded.Mod.Launcher.Lib.Static;
using Reloaded.Mod.Launcher.Lib.Utility;

if (OperatingSystem.IsWindows() && args.Length == 4 && args[0] == "readiness")
{
    ReadinessProbe.Run(args[1], args[2], args[3]);
    return;
}
if (!OperatingSystem.IsWindows() || args.Length != 3 || args[0] != "inject")
    throw new ArgumentException("inject OWNED_FIXTURE_ROOT OFFICIAL_RELEASE_ROOT");
var root = Path.GetFullPath(args[1]);
var official = Path.GetFullPath(args[2]);
if (!File.Exists(Path.Combine(root, ".reloaded-perf-fixture")) || Directory.Exists(Paths.ConfigFolder))
    throw new IOException("Requires an owned fixture and an absent Reloaded profile.");
var config = IConfig<LoaderConfig>.FromPath(Path.Combine(root, "ReloadedII.json"));
config.LoaderPath64 = Path.Combine(official, "Loader", "X64", "Reloaded.Mod.Loader.dll");
config.Bootstrapper64Path = Path.Combine(official, "Loader", "X64", "Bootstrapper", "Reloaded.Mod.Loader.Bootstrapper.dll");
config.ShowConsole = false;
config.LoaderSetupTimeout = 30_000;
var nativeName = "ReloadedPerfTarget-" + Guid.NewGuid().ToString("N");
var native = Path.Combine(root, nativeName + ".exe");
File.Copy(Path.Combine(AppContext.BaseDirectory, "HelloWorld64.exe"), native);
// Only a supplied, owned fixture executable is launched; no existing application is targeted.
foreach (var dll in Directory.GetFiles(Path.Combine(official, "app-local-vc"), "*.dll"))
    File.Copy(dll, Path.Combine(root, Path.GetFileName(dll)));
var slowFolder = Path.Combine(root, "Mods", "slow");
Directory.CreateDirectory(slowFolder);
File.Copy(Path.Combine(AppContext.BaseDirectory, "PerfFixture.Slow.dll"), Path.Combine(slowFolder, "PerfFixture.Slow.dll"));
IConfig<ModConfig>.ToPath(new ModConfig { ModId="synthetic.slow", ModDll="PerfFixture.Slow.dll", CanUnload=false, HasExports=false }, Path.Combine(slowFolder, ModConfig.ConfigFileName));
var appPath = Path.Combine(root, "Apps", "synthetic", "AppConfig.json");
IConfig<ApplicationConfig>.ToPath(new ApplicationConfig("synthetic.app", "Owned native startup fixture", native,
    new[] { "reloaded.sharedlib.hooks", "synthetic.slow" }, root), appPath);
Directory.CreateDirectory(Paths.ConfigFolder);
File.WriteAllText(Path.Combine(Paths.ConfigFolder, ".reloaded-perf-owned"), root);
IConfig<LoaderConfig>.ToPath(config, Paths.LoaderConfigPath);
Environment.SetEnvironmentVariable("RELOADED_PERF_SLOW_ROOT", root);
Resources.Init(new NameResources());
Actions.SynchronizationContext = new InlineContext();
var clock = Stopwatch.StartNew();
var dialogs = new ConcurrentQueue<object>();
Actions.DisplayMessagebox = (title, message, _) => { dialogs.Enqueue(new { elapsedMs=clock.Elapsed.TotalMilliseconds, title, message }); return false; };
Process? target = null;
Task? launch = null;
var observations = new List<object>();
bool suspendedObserved = false, resumedBeforeCompletion = false, ready = false;
bool exitedBeforeCompletion = false;
double? resumedAtMs = null, readyAtMs = null;
try
{
    launch = Task.Run(() => ApplicationLauncher.FromLocationAndArguments(native, "", root).Start());
    var mainThreadId = 0;
    var lastState = "";
    while (clock.Elapsed < TimeSpan.FromSeconds(65))
    {
        target ??= Process.GetProcessesByName(nativeName).SingleOrDefault();
        if (target != null)
        {
            if (target.HasExited)
            {
                exitedBeforeCompletion = !File.Exists(Path.Combine(root, "slow-complete.txt"));
                observations.Add(new { atMs=clock.Elapsed.TotalMilliseconds, state="exited" });
                break;
            }
            try
            {
                target.Refresh();
                if (mainThreadId == 0)
                    mainThreadId = target.Threads.Cast<ProcessThread>().OrderBy(t => t.StartTime).FirstOrDefault()?.Id ?? 0;
                var thread = target.Threads.Cast<ProcessThread>().FirstOrDefault(t => t.Id == mainThreadId);
                if (thread != null)
                {
                    var state = thread.ThreadState == System.Diagnostics.ThreadState.Wait ? "Wait/" + thread.WaitReason : thread.ThreadState.ToString();
                    var suspended = state == "Wait/Suspended";
                    suspendedObserved |= suspended;
                    if (!suspended && suspendedObserved && resumedAtMs == null)
                    {
                        resumedAtMs = clock.Elapsed.TotalMilliseconds;
                        resumedBeforeCompletion = !File.Exists(Path.Combine(root, "slow-complete.txt"));
                    }
                    if (state != lastState) { observations.Add(new { atMs=clock.Elapsed.TotalMilliseconds, state }); lastState=state; }
                }
            }
            // The target can exit between the HasExited check and the thread reads.
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try
            {
                using var map = MemoryMappedFile.OpenExisting($"Reloaded-Mod-Loader-Server-PID-{target.Id}");
                using var view = map.CreateViewAccessor();
                ready = view.ReadByte(4) != 0;
                if (ready && readyAtMs == null) readyAtMs=clock.Elapsed.TotalMilliseconds;
            }
            catch (FileNotFoundException) { }
            if (ready && launch.IsCompleted) break;
        }
        if (launch.IsFaulted) break;
        Thread.Sleep(16);
    }
    var error = launch.Exception?.GetBaseException().ToString();
    Console.WriteLine("RELOADED_PERF_RESULT:" + JsonSerializer.Serialize(new {
        slowStarted=File.Exists(Path.Combine(root,"slow-start.txt")),
        slowCompleted=File.Exists(Path.Combine(root,"slow-complete.txt")),
        suspendedObserved, resumedBeforeCompletion, exitedBeforeCompletion, resumedAtMs, readyAtMs, ready,
        launchCompleted=launch.IsCompleted, error, dialogs=dialogs.ToArray(), observations,
        loaderLog=Directory.Exists(Paths.LogPath) ? string.Join("\n", Directory.GetFiles(Paths.LogPath).Select(ReadSharedLog)) : ""
    }));
}
finally
{
    if (target != null && !target.HasExited) { target.Kill(); target.WaitForExit(5000); }
    if (launch != null) { try { launch.Wait(5000); } catch (AggregateException) { } }
    target?.Dispose();
    if (File.Exists(Path.Combine(Paths.ConfigFolder,".reloaded-perf-owned"))) Directory.Delete(Paths.ConfigFolder, true);
}

static string ReadSharedLog(string path)
{
    try
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }
    catch (IOException ex) { return "Log unavailable: " + ex.Message; }
}

public sealed class NameResources : IDictionaryResourceProvider
{
    public T Get<T>(string name) => (T)(object)name;
    public void Set<T>(string name, T value) { }
    public IDictionaryResource<T> GetResource<T>(string name) => new NameResource<T>(Get<T>(name));
}
public sealed class NameResource<T>(T value) : IDictionaryResource<T>
{
    public T Get() => value;
    public bool TrySet(T other) => false;
}
sealed class InlineContext : SynchronizationContext
{
    public override void Send(SendOrPostCallback callback, object? state) => callback(state);
    public override void Post(SendOrPostCallback callback, object? state) => callback(state);
}
