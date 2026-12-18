namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>Plans folder removal and dependency warnings independently of the frontend.</summary>
internal static class ModDeletion
{
    internal sealed record Target(string Directory, string Id, string Name);
    internal sealed record Plan(Target[] Mods, string[] Directories, string[] Warnings);
    internal sealed record Result(string[] RemovedIds, Exception[] Errors, bool Cancelled = false);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static Plan Prepare(IEnumerable<PathTuple<ModConfig>> selected, PathTuple<ModConfig>[] installed,
        PathTuple<ApplicationConfig>[] applications, string modsRoot)
    {
        modsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsRoot));
        var catalog = installed.ToDictionary(m => Path.GetFullPath(m.Path), Paths);
        var directories = new HashSet<string>(Paths);
        foreach (var mod in selected)
        {
            if (!catalog.ContainsKey(Path.GetFullPath(mod.Path)))
                throw new InvalidOperationException("The selected mod is no longer in the installed catalog.");
            var directory = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(mod.Path))!);
            if (!Below(directory, modsRoot))
                throw new InvalidOperationException("Cannot remove the Mods root or a folder outside it.");
            directories.Add(directory);
        }
        var roots = directories.Where(d => !directories.Any(parent => Below(d, parent))).ToArray();
        // Include nested installed mods in the confirmation and cleanup, since their folders move too.
        var targets = installed.Select(m => new Target(Path.GetDirectoryName(Path.GetFullPath(m.Path))!, m.Config.ModId, m.Config.ModName))
            .Where(m => roots.Any(r => Paths.Equals(m.Directory, r) || Below(m.Directory, r))).ToArray();
        var ids = targets.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var byId = installed.GroupBy(m => m.Config.ModId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Config, StringComparer.OrdinalIgnoreCase);
        foreach (var app in applications)
        {
            var enabled = app.Config.EnabledMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in installed.Where(m => enabled.Contains(m.Config.ModId) && !ids.Contains(m.Config.ModId)))
            {
                var pending = new Stack<string>(mod.Config.ModDependencies);
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (pending.TryPop(out var dependency))
                {
                    if (!visited.Add(dependency)) continue;
                    if (ids.Contains(dependency))
                    {
                        warnings.Add($"{app.Config.AppName}: {mod.Config.ModName} ({mod.Config.ModId}) requires {dependency}");
                        break;
                    }
                    if (byId.TryGetValue(dependency, out var next))
                        foreach (var child in next.ModDependencies) pending.Push(child);
                }
            }
        }
        return new Plan(targets, roots, warnings.ToArray());
    }

    private static bool Below(string path, string parent) => path.StartsWith(parent + Path.DirectorySeparatorChar,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static Task<Result> RemoveAsync(Plan plan, bool permanently = false, Action<string, bool>? remove = null)
    {
        if (!OperatingSystem.IsWindows()) return Task.Run(() => Remove(plan, permanently, remove));
        var completion = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Remove(plan, permanently, remove)); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        // Shell recycle/progress UI runs on its own STA, never the launcher dispatcher.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static Result Remove(Plan plan, bool permanently, Action<string, bool>? remove)
    {
        remove ??= (directory, permanent) => { if (permanent) Directory.Delete(directory, true); else ModTrash.Move(directory); };
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<Exception>();
        var cancelled = false;
        foreach (var directory in plan.Directories)
        {
            try
            {
                remove(directory, permanently);
                if (!Gone(directory)) throw new IOException("The folder was not removed.");
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception error) { errors.Add(new IOException($"Could not remove '{directory}': {error.Message}", error)); }
            // An operation can report an error after moving a folder. Clean references for
            // folders actually gone, while still reporting the error and preserving other IDs.
            // A permanent delete can remove nested mod folders and then fail on the parent, so check each mod's own folder.
            foreach (var mod in plan.Mods.Where(m => Paths.Equals(m.Directory, directory) || Below(m.Directory, directory)))
                if (Gone(mod.Directory))
                    removed.Add(mod.Id);
            if (cancelled) break;
        }
        return new Result(removed.ToArray(), errors.ToArray(), cancelled);
    }

    private static bool Gone(string directory)
    {
        try { File.GetAttributes(directory); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Call on the frontend owner context: mutations stay on it, writes are asynchronous.</summary>
    internal static async Task<Exception[]> CleanupAsync(PathTuple<ApplicationConfig>[] applications, string[] removedIds,
        Func<PathTuple<ApplicationConfig>, Task>? save = null)
    {
        save ??= app => app.SaveAsync();
        var removed = removedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errors = new List<Exception>();
        foreach (var app in applications)
        {
            var oldEnabled = app.Config.EnabledMods;
            var oldSorted = app.Config.SortedMods;
            var enabled = app.Config.EnabledMods.Where(id => !removed.Contains(id)).ToArray();
            var sorted = app.Config.SortedMods.Where(id => !removed.Contains(id)).ToArray();
            if (enabled.Length == app.Config.EnabledMods.Length && sorted.Length == app.Config.SortedMods.Length) continue;
            app.Config.EnabledMods = enabled;
            app.Config.SortedMods = sorted;
            try { await save(app); }
            catch (Exception error)
            {
                app.Config.EnabledMods = oldEnabled;
                app.Config.SortedMods = oldSorted;
                errors.Add(new IOException($"Mods were removed, but application config cleanup failed: '{app.Path}'.", error));
            }
        }
        return errors.ToArray();
    }
}
