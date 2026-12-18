using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.IO.Services;
using Reloaded.Mod.Loader.IO.Structs;
using Reloaded.Mod.Loader.IO.Utility;

// Startup scenarios deliberately use Stopwatch, not a microbenchmark invocation loop.
// The driver starts a fresh process for each sample, reclaiming the services' watchers.
if (args.Length < 3)
    throw new ArgumentException("generate ROOT N PROFILE | measure ROOT CASE");
var root = Path.GetFullPath(args[1]);
if (args[0] == "generate")
{
    if (args.Length != 4) throw new ArgumentException("generate ROOT N PROFILE");
    Generate(root, int.Parse(args[2]), args[3]);
    return;
}
if (args[0] != "measure" || !File.Exists(Path.Combine(root, ".reloaded-perf-fixture")))
    throw new ArgumentException("Expected an owned fixture and measure ROOT CASE.");

var config = IConfig<LoaderConfig>.FromPath(Path.Combine(root, "ReloadedII.json"));
var app = IConfig<ApplicationConfig>.FromPath(Path.Combine(root, "Apps", "synthetic", "AppConfig.json"));
var modsPath = Path.Combine(root, "Mods");
var scenario = args[2];
var serviceSettleMs = int.TryParse(Environment.GetEnvironmentVariable("RELOADED_PERF_SETTLE_MS"), out var settle) ? settle : 0;
if (serviceSettleMs < 0 || serviceSettleMs > 10000) throw new ArgumentOutOfRangeException(nameof(serviceSettleMs));
List<PathTuple<ModConfig>>? mods = null;
ObservableCollection<PathTuple<ModConfig>>? old = null;
ModConfig[]? configs = null;
int notifications = 0;
if (scenario is "dependencies" or "sort" or "app-list" or "refresh" or "config-write")
    mods = ModConfig.GetAllMods(modsPath);
if (scenario is "dependencies" or "sort")
    configs = mods!.Select(m => m.Config).ToArray();
if (scenario == "refresh")
{
    old = new ObservableCollection<PathTuple<ModConfig>>(mods!);
    mods = ModConfig.GetAllMods(modsPath);
    old.CollectionChanged += (_, _) => notifications++;
}
var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
List<ModConfig>? sortedResult = null;
var gen0 = GC.CollectionCount(0);
var gen1 = GC.CollectionCount(1);
var gen2 = GC.CollectionCount(2);
var watch = Stopwatch.StartNew();
int resultCount;
string? diagnostic = null;
switch (scenario)
{
    case "config-write":
        // Bulk configuration persistence after discovery, including atomic temporary-file replacement.
        foreach (var mod in mods!) IConfig<ModConfig>.ToPath(mod.Config, mod.Path);
        IConfig<ApplicationConfig>.ToPath(app, Path.Combine(root, "Apps", "synthetic", "AppConfig.json"));
        IConfig<LoaderConfig>.ToPath(config, Path.Combine(root, "ReloadedII.json"));
        resultCount = mods!.Count + 2;
        break;
    case "discovery":
        resultCount = ModConfig.GetAllMods(modsPath).Count;
        break;
    case "double-discovery":
        resultCount = ModConfig.GetAllMods(modsPath).Count;
        resultCount += ApplicationConfig.GetAllMods(app, out _, modsPath).Count;
        break;
    case "dependencies":
        var deps = ModConfig.GetDependencies(configs!, configs!);
        if (deps.MissingConfigurations.Count != 0)
            throw new InvalidOperationException("Unexpected missing dependency.");
        resultCount = deps.Configurations.Count;
        break;
    case "sort":
        sortedResult = ModConfig.SortMods(configs!);
        resultCount = sortedResult.Count;
        break;
    case "app-list":
        resultCount = ApplicationConfig.GetAllMods(app, mods!).Count;
        break;
    case "refresh":
        Collections.ModifyObservableCollection(old!, mods!);
        resultCount = old!.Count;
        break;
    case "services":
        // Exactly the three config services in Setup.SetupServices, with no UI or process watcher.
        var context = new InlineContext();
        SynchronizationContext.SetSynchronizationContext(context);
        var apps = new ApplicationConfigService(config, context);
        var modService = new ModConfigService(config, context);
        var users = new ModUserConfigService(config, modService, context);
        resultCount = apps.Items.Count + modService.Items.Count + users.Items.Count;
        if (apps.Items.Count != 1 || modService.Items.Count != app.EnabledMods.Length || users.Items.Count != app.EnabledMods.Length)
            throw new InvalidOperationException("Config service initialization was incomplete.");
        if (serviceSettleMs > 0)
        {
            // Include deferred watcher work when comparing total allocation, not just constructor return.
            await Task.Delay(serviceSettleMs);
            resultCount = apps.GetSnapshot().Length + modService.GetSnapshot().Length + users.GetSnapshot().Length;
            if (resultCount != 2 * app.EnabledMods.Length + 1) throw new InvalidOperationException("Catalog changed after initialization.");
        }
        // Keep services alive throughout the measurement window.
        GC.KeepAlive(apps);
        GC.KeepAlive(modService);
        GC.KeepAlive(users);
        break;
    case "runtime-enumeration":
        // Exercise production discovery without runtime registry lookup or downloads/installations.
        resultCount = Reloaded.Mod.Installer.DependencyInstaller.DependencyInstaller.EnumerateRuntimeConfigs(root).ToArray().Length;
        break;
    case "runtime-install-null":
        try
        {
            await Reloaded.Mod.Installer.DependencyInstaller.DependencyInstaller.DownloadAndInstallRuntimesAsync(
                Array.Empty<Reloaded.Mod.Installer.DependencyInstaller.MissingDependency>(), root, null, null);
            resultCount = 0;
        }
        catch (NullReferenceException ex)
        {
            diagnostic = ex.ToString();
            resultCount = 1;
        }
        break;
    case "missing-open":
        // The original implementation exceeds the driver's bound. The fix must surface not-found.
        try
        {
            using var missing = IOEx.OpenFile(Path.Combine(root, "does-not-exist.json"), FileMode.Open, FileAccess.Read);
            throw new InvalidOperationException("Opening a missing file unexpectedly succeeded.");
        }
        catch (FileNotFoundException)
        {
            diagnostic = "System.IO.FileNotFoundException";
            resultCount = 1;
        }
        break;
    default:
        throw new ArgumentException($"Unknown case: {scenario}");
}
watch.Stop();
var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
var collections = new[] { GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2 };
// Diagnostics are printed after the measurements are captured.
if (diagnostic != null) Console.Error.WriteLine(diagnostic);
if (sortedResult != null)
{
    var positions = sortedResult.Select((c, i) => (c.ModId, i)).ToDictionary(x => x.ModId, x => x.i);
    foreach (var mod in sortedResult)
        foreach (var dep in mod.ModDependencies)
            if (positions[dep] >= positions[mod.ModId])
                throw new InvalidOperationException("Invalid dependency order.");
}
Console.WriteLine(JsonSerializer.Serialize(new
{
    scenario, elapsedMs = watch.Elapsed.TotalMilliseconds, allocatedBytes = allocated,
    gen0 = collections[0], gen1 = collections[1], gen2 = collections[2],
    resultCount, notifications, serviceSettleMs, runtime = RuntimeInformation.FrameworkDescription,
    os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    ioAssembly = typeof(ModConfig).Assembly.GetName().Version?.ToString()
}));

static void Generate(string root, int n, string profile)
{
    if (n < 1 || n > 5000 || profile is not ("clean" or "metadata" or "malformed" or "large"))
        throw new ArgumentException("N must be 1..5000 and profile clean|metadata|malformed|large.");
    if (Directory.Exists(root))
        throw new IOException("Fixture destination must not exist.");
    Directory.CreateDirectory(root);
    File.WriteAllText(Path.Combine(root, ".reloaded-perf-fixture"), "Generated fixture; safe to remove as one directory.");
    var mods = Path.Combine(root, "Mods");
    var apps = Path.Combine(root, "Apps");
    var users = Path.Combine(root, "User", "Mods");
    Directory.CreateDirectory(mods);
    Directory.CreateDirectory(apps);
    Directory.CreateDirectory(users);
    var ids = Enumerable.Range(0, n).Select(i => $"synthetic.mod.{i:D4}").ToArray();
    for (var i = 0; i < n; i++)
    {
        var folder = Path.Combine(mods, $"group-{i / 50:D2}", ids[i]);
        Directory.CreateDirectory(folder);
        var mod = new ModConfig
        {
            ModId = ids[i], ModName = $"Synthetic Mod {i:D4}", ModDll = "",
            ModDependencies = i % 10 == 0 ? [] : [ids[i - 1]],
            SupportedAppId = ["synthetic.app"],
            // Export metadata exercises config parsing only, not assembly loading.
            HasExports = i % 5 == 0, CanUnload = false
        };
        if (profile != "clean")
            mod.PluginData["synthetic.update"] = new { version = "1.0.0", url = "https://example.invalid/mod", tags = new[] { "a", "b" } };
        IConfig<ModConfig>.ToPath(mod, Path.Combine(folder, ModConfig.ConfigFileName));
        var userFolder = Path.Combine(users, ids[i]);
        Directory.CreateDirectory(userFolder);
        IConfig<ModUserConfig>.ToPath(new ModUserConfig { ModId = ids[i] }, Path.Combine(userFolder, ModUserConfig.ConfigFileName));
        if (profile == "large" && i % 10 == 0)
            MakeTree(Path.Combine(folder, "assets"), 16, 16);
    }
    if (profile == "large")
        MakeTree(Path.Combine(mods, "loose-assets"), 128, 16);
    if (profile == "malformed")
    {
        var broken = Path.Combine(mods, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, ModConfig.ConfigFileName), "{ malformed");
    }
    var appFolder = Path.Combine(apps, "synthetic");
    Directory.CreateDirectory(appFolder);
    IConfig<ApplicationConfig>.ToPath(new ApplicationConfig
    {
        AppId = "synthetic.app", AppName = "Synthetic benchmark",
        AppLocation = Environment.ProcessPath!, EnabledMods = ids
    }, Path.Combine(appFolder, ApplicationConfig.ConfigFileName));
    IConfig<LoaderConfig>.ToPath(new LoaderConfig
    {
        ApplicationConfigDirectory = apps, ModConfigDirectory = mods, ModUserConfigDirectory = users,
        PluginConfigDirectory = Path.Combine(root, "Plugins"), ShowConsole = false
    }, Path.Combine(root, "ReloadedII.json"));
    Directory.CreateDirectory(Path.Combine(root, "Loader"));
    File.WriteAllText(Path.Combine(root, "Loader", "synthetic.runtimeconfig.json"), "{}");
    Console.WriteLine(JsonSerializer.Serialize(new { root, n, profile, files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count() }));
}

static void MakeTree(string root, int directories, int filesPerDirectory)
{
    for (var d = 0; d < directories; d++)
    {
        var folder = Path.Combine(root, $"branch-{d:D3}", "nested");
        Directory.CreateDirectory(folder);
        for (var f = 0; f < filesPerDirectory; f++)
            File.WriteAllText(Path.Combine(folder, $"asset-{f:D3}.bin"), "synthetic");
    }
}

sealed class InlineContext : SynchronizationContext
{
    public override void Send(SendOrPostCallback callback, object? state) => callback(state);
    public override void Post(SendOrPostCallback callback, object? state) => callback(state);
}
