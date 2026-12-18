using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.IO.Structs;

internal static class RealInstallPreview
{
    internal static void Run(string installation, string? output = null)
    {
        var root = Path.GetFullPath(installation);
        if (!File.Exists(Path.Combine(root, ".reloaded-real-preview-owned")))
            throw new ArgumentException("Requires an owned copy of the user installation.");
        if (output != null && !Path.GetFullPath(output).StartsWith(Path.GetDirectoryName(root)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Output must remain in the owned artifact directory.");
        var method = typeof(PublishModDialogViewModel).GetMethod("GetExcludedFiles", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("Preview measurement helper unavailable.");
        var rows = new List<object>();
        using var process = Process.GetCurrentProcess();
        var total = Stopwatch.StartNew();
        var cpuAtStart = process.TotalProcessorTime;
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Mods"), ModConfig.ConfigFileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            // The actual discovered path replaces any stale installation root. Never save this input config.
            var config = IConfig<ModConfig>.FromPath(path);
            var model = new PublishModDialogViewModel(new PathTuple<ModConfig>(path, config));
            var allocated = GC.GetTotalAllocatedBytes(true);
            var cpu = process.TotalProcessorTime;
            var gen0 = GC.CollectionCount(0); var gen1 = GC.CollectionCount(1); var gen2 = GC.CollectionCount(2);
            var watch = Stopwatch.StartNew();
            var excluded = (HashSet<string>)method.Invoke(model, null)!;
            watch.Stop();
            var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            allocated = GC.GetTotalAllocatedBytes(true) - allocated;
            var collections = new[] { GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2 };
            var normalized = excluded.Select(value => value.Replace('\\', '/')).Order(StringComparer.Ordinal);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', normalized))));
            rows.Add(new
            {
                config = Path.GetRelativePath(root, path).Replace('\\', '/'), id = config.ModId, name = config.ModName,
                files = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.*", SearchOption.AllDirectories).Count(),
                ignored = excluded.Count, ignoredSetSha256 = digest,
                ignorePatterns = config.IgnoreRegexes.Count, includePatterns = model.IncludeRegexes.Count,
                elapsedMs = watch.Elapsed.TotalMilliseconds, cpuMs, allocatedBytes = allocated,
                gen0 = collections[0], gen1 = collections[1], gen2 = collections[2]
            });
        }
        total.Stop(); process.Refresh();
        var json = JsonSerializer.Serialize(new
        {
            rows, totalElapsedMs = total.Elapsed.TotalMilliseconds,
            totalCpuMs = (process.TotalProcessorTime - cpuAtStart).TotalMilliseconds,
            peakWorkingSetBytes = process.PeakWorkingSet64, workingSetBytes = process.WorkingSet64,
            managedHeapBytes = GC.GetTotalMemory(false), totalAllocatedBytes = GC.GetTotalAllocatedBytes(true),
            method = "One real preview per mod config; helper timing excludes config/model setup, file-count validation and set hashing. Total process work includes these. No network, original-config writes or forced GC.",
            launcherLibrarySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PublishModDialogViewModel).Assembly.Location)))
        });
        if (output != null) File.WriteAllText(output, json);
        Console.WriteLine(json);
    }
}
