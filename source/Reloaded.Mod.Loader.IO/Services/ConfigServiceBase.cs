using static Reloaded.Mod.Loader.IO.Utility.FileSystemWatcherFactory;

namespace Reloaded.Mod.Loader.IO.Services;

/// <summary>Discovers configs off-context and publishes complete snapshots on the owning context.</summary>
public abstract class ConfigServiceBase<TConfigType> : ObservableObject, IDisposable where TConfigType : IConfig<TConfigType>, new()
{
    // Keep the public collection/property types compatible with existing consumers.
    public ObservableCollection<PathTuple<TConfigType>> Items { get; set; } = new BatchObservableCollection<PathTuple<TConfigType>>();
    public Dictionary<string, PathTuple<TConfigType>> ItemsByPath { get; set; } = new(PathComparer);
    public Dictionary<string, PathTuple<TConfigType>> ItemsByFolder { get; set; } = new(PathComparer);
    public string ConfigDirectory { get; private set; }
    public string ItemFileName { get; private set; }
    public event Action<PathTuple<TConfigType>> OnAddItem;
    public event Action<PathTuple<TConfigType>> OnRemoveItem;

    private static readonly StringComparer PathComparer = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private readonly object _stateGate = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private SynchronizationContext _context = SynchronizationContext.Current;
    private Func<List<PathTuple<TConfigType>>> _getAllConfigs;
    private bool _disposed;

    /// <summary>Initializes discovery and monitoring. The supplied context owns all collection/index mutations.</summary>
    public void Initialize(string configDirectory, string itemFileName, Func<List<PathTuple<TConfigType>>> getAllConfigs, SynchronizationContext context = null, bool useBigBuffers = false)
    {
        if (_getAllConfigs != null) throw new InvalidOperationException("The config service is already initialized.");
        _context = context ?? _context;
        ConfigDirectory = configDirectory;
        ItemFileName = itemFileName;
        _getAllConfigs = getAllConfigs;
        try
        {
            _watchers.Add(Create(ConfigDirectory, null, OnRename, FileSystemWatcherEvents.Renamed, true, "*.json", useBigBuffers));
            _watchers.Add(Create(ConfigDirectory, OnCreateFolder, null, FileSystemWatcherEvents.Created, true, "*.*", useBigBuffers));
            _watchers.Add(Create(ConfigDirectory, OnCreateFile, null, FileSystemWatcherEvents.Created, true, "*.json", useBigBuffers));
            _watchers.Add(Create(ConfigDirectory, OnUpdateFile, null, FileSystemWatcherEvents.Changed, true, "*.json", useBigBuffers));
            _watchers.Add(Create(ConfigDirectory, OnDeleteFile, null, FileSystemWatcherEvents.Deleted, true, useBigBuffers: useBigBuffers));
            _watchers.Add(Create(ConfigDirectory, OnDeleteDirectory, null, FileSystemWatcherEvents.Deleted, true, "*.*", useBigBuffers));
            _watchers.Add(Create(ConfigDirectory, null, OnRenameDirectory, FileSystemWatcherEvents.Renamed, true, "*.*", useBigBuffers));
            RefreshCore();
        }
        catch { Dispose(); throw; }
    }

    public void MoveFolder(string newDirectory) => throw new NotImplementedException("This feature will be implemented in the future.");

    /// <summary>Reads on the caller thread, then synchronously publishes once on the owner.</summary>
    public virtual void ForceRefresh() => RefreshCore();

    private void RefreshCore()
    {
        var next = _getAllConfigs();
        OnOwner(() => ApplySnapshot(next), wait: true);
    }

    /// <summary>Gets a stable array for background consumers. Public collections/indexes remain owner-context APIs.</summary>
    public PathTuple<TConfigType>[] GetSnapshot()
    {
        lock (_stateGate) return Items.ToArray();
    }

    private void OnOwner(Action action, bool wait = false)
    {
        void Apply() { lock (_stateGate) { if (!_disposed) action(); } }
        lock (_stateGate)
        {
            if (_disposed) return;
            if (_context == null || ReferenceEquals(SynchronizationContext.Current, _context)) { action(); return; }
            // Serialize posting with disposal, so no new callback is posted after Dispose returns.
            if (!wait) { _context.Post(_ => Apply(), null); return; }
        }
        // Never hold the state lock while waiting for the owner.
        _context.Send(_ => Apply(), null);
    }

    /// <summary>Updates derived indexes before subscribers see the collection snapshot.</summary>
    protected virtual void OnSnapshotApplied(IReadOnlyList<PathTuple<TConfigType>> items) { }

    private void ApplySnapshot(IEnumerable<PathTuple<TConfigType>> incoming)
    {
        var remaining = new Dictionary<string, PathTuple<TConfigType>>(PathComparer);
        foreach (var item in incoming) remaining[item.Path] = item;
        var next = new List<PathTuple<TConfigType>>(remaining.Count);
        var removed = new List<PathTuple<TConfigType>>();
        // Preserve both identity and display order for retained paths, including config-only edits.
        foreach (var existing in Items)
        {
            if (!remaining.Remove(existing.Path, out var value)) { removed.Add(existing); continue; }
            next.Add(existing.Equals(value) ? existing : value);
        }
        var added = remaining.Values.ToArray();
        next.AddRange(added);
        var changed = next.Count != Items.Count;
        for (var i = 0; !changed && i < next.Count; i++) changed = !ReferenceEquals(next[i], Items[i]);

        // Dictionaries refer to the exact instances being published, not discarded reparsed objects.
        ItemsByPath.Clear();
        ItemsByFolder.Clear();
        foreach (var item in next)
        {
            ItemsByPath[item.Path] = item;
            ItemsByFolder[Path.GetDirectoryName(item.Path)] = item;
        }
        OnSnapshotApplied(next);
        if (changed)
        {
            if (Items is BatchObservableCollection<PathTuple<TConfigType>> batch) batch.ReplaceAll(next);
            else Collections.ModifyObservableCollection(Items, next); // Existing custom collection setters remain supported.
        }
        foreach (var item in removed) OnRemoveItem?.Invoke(item);
        foreach (var item in added) OnAddItem?.Invoke(item);
    }

    protected virtual void AddItem(PathTuple<TConfigType> itemTuple)
    {
        var next = Items.Where(x => !string.Equals(x.Path, itemTuple.Path, PathComparison)).ToList();
        // ApplySnapshot preserves the current order of existing paths.
        next.Add(itemTuple);
        ApplySnapshot(next);
    }

    private void OnRename(object sender, RenamedEventArgs e)
    {
        CreateFileHandler(e.FullPath);
        OnOwner(() => RemoveWhere(x => string.Equals(x.Path, e.OldFullPath, PathComparison)));
    }

    private void OnRenameDirectory(object sender, RenamedEventArgs e)
    {
        if (!Directory.Exists(e.FullPath) || Directory.Exists(e.OldFullPath)) return;
        OnDeleteDirectory(sender, new FileSystemEventArgs(WatcherChangeTypes.Deleted, e.OldFullPath, null));
        OnCreateFolder(sender, new FileSystemEventArgs(WatcherChangeTypes.Created, e.FullPath, null));
    }

    private void OnCreateFolder(object sender, FileSystemEventArgs e)
    {
        if (!Directory.Exists(e.FullPath)) return;
        try
        {
            var configs = ConfigReader<TConfigType>.ReadConfigurations(Path.TrimEndingDirectorySeparator(e.FullPath), ItemFileName, maxDepth: int.MaxValue, recurseOnFound: false);
            OnOwner(() => { foreach (var item in configs) AddItem(item); });
        }
        catch (IOException error) { ConfigReadDiagnostics.Report(e.FullPath, error); }
        catch (UnauthorizedAccessException error) { ConfigReadDiagnostics.Report(e.FullPath, error); }
    }

    private void OnDeleteDirectory(object sender, FileSystemEventArgs e)
    {
        var deleted = Path.TrimEndingDirectorySeparator(e.FullPath);
        var prefix = deleted + Path.DirectorySeparatorChar;
        OnOwner(() => RemoveWhere(x =>
        {
            var folder = Path.GetDirectoryName(x.Path);
            return string.Equals(folder, deleted, PathComparison) || folder.StartsWith(prefix, PathComparison);
        }));
    }

    private void OnDeleteFile(object sender, FileSystemEventArgs e) =>
        OnOwner(() => RemoveWhere(x => string.Equals(x.Path, e.FullPath, PathComparison)));

    private void RemoveWhere(Func<PathTuple<TConfigType>, bool> predicate) => ApplySnapshot(Items.Where(x => !predicate(x)).ToArray());
    private void OnCreateFile(object sender, FileSystemEventArgs e) => CreateFileHandler(e.FullPath);
    private void OnUpdateFile(object sender, FileSystemEventArgs e) => CreateFileHandler(e.FullPath);
    private void CreateFileHandler(string fullPath)
    {
        if (!IsFileInItemFolder(fullPath) || !Path.GetFileName(fullPath).Equals(ItemFileName, StringComparison.OrdinalIgnoreCase)) return;
        if (ConfigReader<TConfigType>.TryReadConfiguration(fullPath, out var config))
            OnOwner(() => AddItem(new PathTuple<TConfigType>(fullPath, config)));
    }

    private bool IsFileInItemFolder(string filePath)
    {
        var parent = Path.GetDirectoryName(Path.GetDirectoryName(filePath));
        var prefix = Path.TrimEndingDirectorySeparator(ConfigDirectory) + Path.DirectorySeparatorChar;
        return parent != null && (parent + Path.DirectorySeparatorChar).StartsWith(prefix, PathComparison);
    }

    /// <summary>Stops monitoring. Already-posted callbacks become no-ops.</summary>
    public virtual void Dispose()
    {
        FileSystemWatcher[] watchers;
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            watchers = _watchers.ToArray();
            _watchers.Clear();
        }
        foreach (var watcher in watchers) watcher.Dispose();
    }
}
