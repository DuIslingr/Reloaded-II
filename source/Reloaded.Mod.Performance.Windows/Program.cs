using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Reloaded.Mod.Loader.IO;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.IO.Services;
using Reloaded.Mod.Loader.IO.Structs;
using Reloaded.Mod.Launcher.Lib;
using Reloaded.Mod.Launcher.Lib.Models.ViewModel;
using Reloaded.Mod.Launcher.Lib.Models.ViewModel.Application;
using Reloaded.Mod.Launcher.Lib.Static;
using Reloaded.Mod.Launcher.Lib.Utility.Interfaces;
using LauncherIoC = Reloaded.Mod.Launcher.Lib.IoC;

if (OperatingSystem.IsWindows() && args.Length is 2 or 3 && args[0] == "preview-install")
{
    var output = args.Length == 3 ? args[2] : null;
    if (output != null) File.WriteAllText(output + ".entered", "Entered preview mode");
    try { RealInstallPreview.Run(args[1], output); }
    catch (Exception error)
    {
        if (output != null) File.WriteAllText(output + ".error", error.ToString());
        else Console.Error.WriteLine(error);
        Environment.ExitCode = 1;
    }
    return;
}

RunBaseline(args);

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static void RunBaseline(string[] args)
{
if (!OperatingSystem.IsWindows() || args.Length != 3)
    throw new ArgumentException("Windows only: prepare|measure ROOT CASE");
var root = Path.GetFullPath(args[1]);
var scenario = args[2];
if (!File.Exists(Path.Combine(root, ".reloaded-perf-fixture")))
    throw new ArgumentException("Not a generated fixture.");
var configPath = Path.Combine(root, "ReloadedII.json");
var config = IConfig<LoaderConfig>.FromPath(configPath);
var appPath = Path.Combine(root, "Apps", "synthetic", "AppConfig.json");
var app = IConfig<ApplicationConfig>.FromPath(appPath);
if (args[0] == "probe" && scenario == "mapping-probe")
{
    var mappingType = typeof(Reloaded.Mod.Loader.Loader).Assembly.GetType("Reloaded.Mod.Loader.IPC.ReloadedMappedFile", throwOnError: true)!;
    using var mapping = (IDisposable)Activator.CreateInstance(mappingType, Environment.ProcessId)!;
    var exists = mappingType.GetMethod("Exists")!.CreateDelegate<Func<int, bool>>();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    using var process = Process.GetCurrentProcess();
    process.Refresh();
    var before = process.HandleCount;
    var gen0Before = GC.CollectionCount(0);
    for (var i = 0; i < 512; i++)
        if (!exists(Environment.ProcessId)) throw new InvalidOperationException("Mapping disappeared");
    process.Refresh();
    var after = process.HandleCount;
    var gen0During = GC.CollectionCount(0) - gen0Before;
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    process.Refresh();
    Console.WriteLine(JsonSerializer.Serialize(new { probes = 512, handlesBefore = before, handlesAfter = after,
        handlesAfterFinalizers = process.HandleCount, gen0During, runtime = RuntimeInformation.FrameworkDescription }));
    return;
}
if (args[0] == "prepare")
{
    app.AppLocation = Environment.ProcessPath!;
    IConfig<ApplicationConfig>.ToPath(app, appPath);
    foreach (var mod in ModConfig.GetAllMods(Path.Combine(root, "Mods")))
    {
        var i = int.Parse(mod.Config.ModId.Split('.').Last());
        var hasExports = i % 5 == 0;
        var managed = scenario != "loader-assets";
        mod.Config.ModDll = managed ? (hasExports ? "PerfFixture.Exports.dll" : "PerfFixture.Plain.dll") : "";
        mod.Config.CanUnload = scenario == "loader-mixed-fresh" ? null : false;
        mod.Config.HasExports = scenario == "loader-mixed-fresh" ? null : hasExports;
        if (managed)
            File.Copy(Path.Combine(AppContext.BaseDirectory, mod.Config.ModDll),
                Path.Combine(Path.GetDirectoryName(mod.Path)!, mod.Config.ModDll), overwrite: true);
        mod.Save();
    }
    Console.WriteLine("prepared");
    return;
}
if (args[0] != "measure") throw new ArgumentException("Expected prepare or measure.");
// Never overwrite an existing user's Reloaded folder. This test owns its temporary folder in full.
if (Directory.Exists(Paths.ConfigFolder))
    throw new IOException("Refusing to touch an existing Reloaded profile: use an isolated Windows account.");
Directory.CreateDirectory(Paths.ConfigFolder);
File.WriteAllText(Path.Combine(Paths.ConfigFolder, ".reloaded-perf-owned"), root);
Reloaded.Mod.Loader.Loader? loader = null;
ApplicationViewModel? applicationModel = null;
ConfigureModsViewModel? modListModel = null;
ApplicationConfigService? apps = null;
ModConfigService? mods = null;
ModUserConfigService? users = null;
try
{
    IConfig<LoaderConfig>.ToPath(config, Paths.LoaderConfigPath);
    var context = new InlineContext();
    SynchronizationContext.SetSynchronizationContext(context);
    Actions.SynchronizationContext = context;
    PathTuple<ApplicationConfig>? appTuple = null;
    var rebuilds = 0;
    var notifications = 0;
    if (scenario.StartsWith("launcher"))
    {
        // IoC's static constructor reads the owned profile and registers LoaderConfig itself.
        _ = LauncherIoC.GetConstant<LoaderConfig>();
        LauncherIoC.BindToConstant<IProcessWatcher>(new NoProcessWatcher());
        if (scenario.StartsWith("launcher-refresh", StringComparison.Ordinal))
        {
            apps = new ApplicationConfigService(config, context);
            mods = new ModConfigService(config, context);
            users = new ModUserConfigService(config, mods, context);
            appTuple = apps.Items.Single();
            applicationModel = new ApplicationViewModel(appTuple, mods, users, config);
            modListModel = new ConfigureModsViewModel(applicationModel, users);
            if (scenario == "launcher-refresh-edited")
                foreach (var tuple in mods.GetSnapshot()) tuple.Config.ModName += " (stale snapshot)";
            mods.Items.CollectionChanged += (_, _) => notifications++;
            applicationModel.OnGetModsForThisApp += () => rebuilds++;
        }
    }
    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    var plainAssemblyLoads = 0;
    var exportAssemblyLoads = 0;
    AssemblyLoadEventHandler onAssemblyLoad = (_, e) =>
    {
        var name = e.LoadedAssembly.GetName().Name;
        if (name == "PerfFixture.Plain") Interlocked.Increment(ref plainAssemblyLoads);
        if (name == "PerfFixture.Exports") Interlocked.Increment(ref exportAssemblyLoads);
    };
    AppDomain.CurrentDomain.AssemblyLoad += onAssemblyLoad;
    var gen0 = GC.CollectionCount(0);
    var gen1 = GC.CollectionCount(1);
    var gen2 = GC.CollectionCount(2);
    var watch = Stopwatch.StartNew();
    int count;
    if (scenario.StartsWith("loader"))
    {
        loader = new Reloaded.Mod.Loader.Loader();
        loader.LoadForAppConfig(Reloaded.Mod.Loader.Loader.FindThisApplication(loader.LoaderConfig, out _));
        count = loader.Manager.GetLoadedMods().Length;
    }
    else if (scenario == "launcher-init")
    {
        apps = new ApplicationConfigService(config, context);
        mods = new ModConfigService(config, context);
        users = new ModUserConfigService(config, mods, context);
        appTuple = apps.Items.Single();
        applicationModel = new ApplicationViewModel(appTuple, mods, users, config);
        modListModel = new ConfigureModsViewModel(applicationModel, users);
        count = modListModel.AllMods!.Count;
    }
    else if (scenario.StartsWith("launcher-refresh", StringComparison.Ordinal))
    {
        mods!.ForceRefresh();
        count = modListModel!.AllMods!.Count;
    }
    else throw new ArgumentException("Unknown Windows scenario.");
    watch.Stop();
    AppDomain.CurrentDomain.AssemblyLoad -= onAssemblyLoad;
    var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
    var collections = new[] { GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2 };
    if (count != app.EnabledMods.Length) throw new InvalidOperationException("Not all mods appeared.");
    if (loader != null && scenario != "loader-assets")
        foreach (var mod in loader.Manager.GetLoadedMods())
            if (mod.Mod == null || !Equals(mod.Mod.GetType().GetProperty("Started")!.GetValue(mod.Mod), true))
                throw new InvalidOperationException("Managed fixture Start was not called.");
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        scenario, elapsedMs = watch.Elapsed.TotalMilliseconds, allocatedBytes = allocated,
        gen0 = collections[0], gen1 = collections[1], gen2 = collections[2],
        resultCount = count, notifications, rebuilds, plainAssemblyLoads, exportAssemblyLoads,
        runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        loaderVersion = typeof(Reloaded.Mod.Loader.Loader).Assembly.GetName().Version?.ToString()
    }));
}
finally
{
    modListModel?.Dispose();
    applicationModel?.Dispose();
    loader?.Logger.Shutdown();
    loader?.Dispose();
    users?.Dispose();
    mods?.Dispose();
    apps?.Dispose();
    // Delete only the profile created by this process, never an existing user profile.
    var marker = Path.Combine(Paths.ConfigFolder, ".reloaded-perf-owned");
    if (File.Exists(marker) && File.ReadAllText(marker) == root)
        Directory.Delete(Paths.ConfigFolder, recursive: true);
}
}

sealed class InlineContext : SynchronizationContext
{
    public override void Send(SendOrPostCallback callback, object? state) => callback(state);
    public override void Post(SendOrPostCallback callback, object? state) => callback(state);
}

sealed class NoProcessWatcher : IProcessWatcher
{
#pragma warning disable CS0067
    public event ProcessArrived? OnNewProcess;
    public event ProcessExited? OnRemovedProcess;
#pragma warning restore CS0067
    public void Dispose() { }
}
