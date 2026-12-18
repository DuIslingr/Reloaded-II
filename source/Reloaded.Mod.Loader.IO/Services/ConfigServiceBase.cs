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
    private readonly HashSet<string> _pendingPaths = new(PathComparer);
    private Timer _changeTimer;
    private bool _refreshPending;
    private bool _processingChanges;
    private const int ChangeQuietPeriodMs = 75;
    private const int MaxChangeDelayMs = 500;
    private long _firstPendingTick;
    private long _readSequence;
    private long _lastFullPublication;
    private readonly Dictionary<string, long> _pathPublications = new(PathComparer);
    private readonly Dictionary<string, int> _lockedRetries = new(PathComparer);
    private const int MaxLockedRetries = 5;
    private int _listingRetries;
    private const int MaxListingRetries = 5;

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
            _changeTimer = new Timer(ProcessPendingChanges, null, Timeout.Infinite, Timeout.Infinite);
            _watchers.Add(FileSystemWatcherFactory.CreateForConfigs(ConfigDirectory, ItemFileName, false,
                OnFileChange, OnFileRename, OnWatcherError, useBigBuffers));
            _watchers.Add(FileSystemWatcherFactory.CreateForConfigs(ConfigDirectory, ItemFileName, true,
                OnDirectoryChange, OnDirectoryRename, OnWatcherError, useBigBuffers));
            RefreshCore();
        }
        catch { Dispose(); throw; }
    }

    public void MoveFolder(string newDirectory) => throw new NotImplementedException("This feature will be implemented in the future.");

    /// <summary>Reads on the caller thread, then synchronously publishes once on the owner.</summary>
    public virtual void ForceRefresh() => RefreshCore();

    private void RefreshCore()
    {
        var sequence = Interlocked.Increment(ref _readSequence);
        List<PathTuple<TConfigType>> next;
        HashSet<string> lockedPaths;
        try { next = ReadAllConfigs(out lockedPaths); }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            // The folders could not be listed completely. Keep the current list instead of treating what is missing
            // as removed, and try again shortly.
            ConfigReadDiagnostics.Report(ConfigDirectory, error);
            lock (_stateGate) _listingRetries = 0;
            QueueRefresh();
            return;
        }

        lock (_stateGate) _listingRetries = 0;
        RetryLockedFiles(lockedPaths);
        OnOwner(() => PublishFullSnapshot(next, sequence, lockedPaths), wait: true);
    }

    // Reads all configs, leaving out (and reporting) any that are missing required values.
    // lockedPaths receives the config files that were left out because another process had them locked.
    private List<PathTuple<TConfigType>> ReadAllConfigs(out HashSet<string> lockedPaths)
    {
        var previousLockedPaths = ConfigReadDiagnostics.LockedPaths;
        lockedPaths = ConfigReadDiagnostics.LockedPaths = new HashSet<string>(PathComparer);
        List<PathTuple<TConfigType>> items;
        try { items = _getAllConfigs(); }
        finally { ConfigReadDiagnostics.LockedPaths = previousLockedPaths; }

        items.RemoveAll(item =>
        {
            var error = GetConfigError(item.Config);
            if (error != null) ConfigReadDiagnostics.Report(item.Path, new InvalidDataException(error));
            return error != null;
        });
        return items;
    }

    /// <summary>
    /// Returns why a config that was read successfully can't be used (e.g. a required value is missing), or null if it can.
    /// Such configs are reported and treated like a file that failed to read.
    /// </summary>
    protected virtual string GetConfigError(TConfigType config) => null;

    /// <summary>
    /// Returns true if <paramref name="updated"/> can replace <paramref name="current"/> from the same file without
    /// changing which configs a full re-read would find (e.g. the mod ID is unchanged). Otherwise everything is re-read,
    /// and the old config is reported as removed and the new one as added.
    /// </summary>
    protected virtual bool IsSameEntry(TConfigType current, TConfigType updated) => true;

    // A slow, older read must not roll back a newer snapshot or a newer file update/deletion.
    private void PublishFullSnapshot(IEnumerable<PathTuple<TConfigType>> incoming, long sequence, HashSet<string> lockedPaths)
    {
        if (sequence < _lastFullPublication) { QueueRefresh(); return; }
        var next = new Dictionary<string, PathTuple<TConfigType>>(PathComparer);
        foreach (var item in incoming) next[item.Path] = item;

        // A config that was locked during the read is still there: keep it as it was (it is read again shortly).
        foreach (var path in lockedPaths)
        {
            if (!next.ContainsKey(path) && ItemsByPath.TryGetValue(path, out var current))
                next[path] = current;
        }

        foreach (var published in _pathPublications)
        {
            if (published.Value <= sequence) continue;
            if (ItemsByPath.TryGetValue(published.Key, out var current)) next[published.Key] = current;
            else next.Remove(published.Key);
        }
        _lastFullPublication = sequence;
        foreach (var key in _pathPublications.Where(x => x.Value <= sequence).Select(x => x.Key).ToArray())
            _pathPublications.Remove(key);
        ApplySnapshot(next.Values);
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
        var added = new List<PathTuple<TConfigType>>();
        // Preserve both identity and display order for retained paths, including config-only edits.
        foreach (var existing in Items)
        {
            if (!remaining.Remove(existing.Path, out var value)) { removed.Add(existing); continue; }
            if (existing.Equals(value)) { next.Add(existing); continue; }
            next.Add(value);
            // A different config in the same file (e.g. the mod ID changed) is a removal and an addition for subscribers.
            if (!IsSameEntry(existing.Config, value.Config)) { removed.Add(existing); added.Add(value); }
        }
        added.AddRange(remaining.Values);
        next.AddRange(remaining.Values);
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
        _pathPublications[itemTuple.Path] = Interlocked.Increment(ref _readSequence);
        var next = Items.Where(x => !string.Equals(x.Path, itemTuple.Path, PathComparison)).ToList();
        // ApplySnapshot preserves the current order of existing paths.
        next.Add(itemTuple);
        ApplySnapshot(next);
    }

    private void OnFileChange(object sender, FileSystemEventArgs e) => QueueFile(e.FullPath);
    private void OnFileRename(object sender, RenamedEventArgs e)
    {
        QueueFile(e.OldFullPath);
        QueueFile(e.FullPath);
    }
    private void OnDirectoryChange(object sender, FileSystemEventArgs e) => QueueRefresh();
    private void OnDirectoryRename(object sender, RenamedEventArgs e) => QueueRefresh();
    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        lock (_stateGate) { if (_disposed) return; }
        var error = e.GetException();
        // An overflow only means events were lost (common during large copies, and under Wine); the full re-read
        // below recovers from it, so it isn't an error to show.
        if (error is InternalBufferOverflowException) Trace.TraceWarning($"Change notifications for '{ConfigDirectory}' overflowed; reading all configurations again.");
        else ConfigReadDiagnostics.Report(ConfigDirectory, error);
        QueueRefresh(); // Recover catalog membership after a lost/overflowed event stream.
    }

    private void QueueFile(string path)
    {
        if (!IsFileInItemFolder(path) || !Path.GetFileName(path).Equals(ItemFileName, StringComparison.OrdinalIgnoreCase) || IsIgnoredItemPath(path)) return;
        lock (_stateGate)
        {
            if (_disposed) return;
            _pendingPaths.Add(path);
            ScheduleChanges();
        }
    }
    private void QueueRefresh()
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _refreshPending = true;
            ScheduleChanges();
        }
    }

    // Quiet bursts collapse to one read; continuous traffic cannot postpone work forever.
    private void ScheduleChanges()
    {
        var now = Environment.TickCount64;
        if (_firstPendingTick == 0) _firstPendingTick = now;
        var delay = (int)Math.Max(0, Math.Min(ChangeQuietPeriodMs, MaxChangeDelayMs - (now - _firstPendingTick)));
        _changeTimer.Change(delay, Timeout.Infinite);
    }

    private void ProcessPendingChanges(object state)
    {
        string[] paths;
        bool refresh;
        lock (_stateGate)
        {
            if (_disposed) return;
            if (_processingChanges) { _changeTimer.Change(ChangeQuietPeriodMs, Timeout.Infinite); return; }
            _processingChanges = true;
            paths = _pendingPaths.ToArray();
            _pendingPaths.Clear();
            _firstPendingTick = 0;
            refresh = _refreshPending;
            _refreshPending = false;
        }
        try
        {
            var sequence = Interlocked.Increment(ref _readSequence);
            if (refresh)
            {
                var next = ReadAllConfigs(out var lockedPaths);
                lock (_stateGate) _listingRetries = 0;
                RetryLockedFiles(lockedPaths);
                OnOwner(() => PublishFullSnapshot(next, sequence, lockedPaths));
            }
            else if (paths.Length > 0)
                ApplyFileUpdates(paths, sequence);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            // As in RefreshCore: the folders could not be listed completely, so keep the current list and
            // try again shortly (a few times at most, so a folder that stays unreadable isn't polled forever).
            ConfigReadDiagnostics.Report(ConfigDirectory, error);
            lock (_stateGate)
            {
                if (!_disposed && _listingRetries < MaxListingRetries)
                {
                    _listingRetries++;
                    _refreshPending = true; // Scheduled below.
                }
            }
        }
        finally
        {
            lock (_stateGate)
            {
                _processingChanges = false;
                if (!_disposed && (_refreshPending || _pendingPaths.Count > 0))
                    ScheduleChanges();
            }
        }
    }

    /// <summary>True for item files that full scans also skip, so file watcher updates must not add them either.</summary>
    protected virtual bool IsIgnoredItemPath(string filePath) => false;

    private bool IsFileInItemFolder(string filePath)
    {
        var parent = Path.GetDirectoryName(Path.GetDirectoryName(filePath));
        var prefix = Path.TrimEndingDirectorySeparator(ConfigDirectory) + Path.DirectorySeparatorChar;
        return parent != null && (parent + Path.DirectorySeparatorChar).StartsWith(prefix, PathComparison);
    }

    // Re-reads the given config files and applies the result.
    private void ApplyFileUpdates(string[] paths, long sequence)
    {
        var updates = new Dictionary<string, PathTuple<TConfigType>>(PathComparer);
        foreach (var path in paths)
        {
            try
            {
                var config = IConfig<TConfigType>.FromPath(path);
                var error = GetConfigError(config);
                if (error != null) { ConfigReadDiagnostics.Report(path, new InvalidDataException(error)); continue; }
                updates[path] = new PathTuple<TConfigType>(path, config);
                lock (_stateGate) _lockedRetries.Remove(path);
            }
            catch (FileNotFoundException) { updates[path] = null; }
            catch (DirectoryNotFoundException) { updates[path] = null; }
            catch (IOException error) when (IOEx.IsSharingViolation(error))
            {
                if (!RetryLockedFile(path)) ConfigReadDiagnostics.Report(path, error);
            }
            catch (Exception error) when (error is JsonException || error is IOException || error is UnauthorizedAccessException)
            { ConfigReadDiagnostics.Report(path, error); }
        }
        OnOwner(() =>
        {
            if (sequence < _lastFullPublication) { QueueRefresh(); return; }
            var next = new Dictionary<string, PathTuple<TConfigType>>(PathComparer);
            foreach (var item in Items) next[item.Path] = item;
            foreach (var update in updates)
            {
                if (_pathPublications.TryGetValue(update.Key, out var newer) && newer > sequence)
                { QueueRefresh(); continue; }
                var known = ItemsByPath.TryGetValue(update.Key, out var current);
                if (update.Value == null)
                {
                    // Record the deletion even for a path not in the list yet, so an older full read that still saw
                    // the file can't add it back.
                    _pathPublications[update.Key] = sequence;
                    if (!known) continue;
                    next.Remove(update.Key);
                }
                // Only an edit of a config already in the list is applied directly. A new file, or a changed mod ID,
                // can change which configs are found (e.g. a config nested inside another mod's folder, or a duplicate
                // mod ID), so re-read everything to apply the same rules as a full refresh.
                else if (!known || !IsSameEntry(current.Config, update.Value.Config)) QueueRefresh();
                else
                {
                    _pathPublications[update.Key] = sequence;
                    next[update.Key] = update.Value;
                }
            }
            ApplySnapshot(next.Values);
            // Bound retained deletion/version records during long watcher-only sessions.
            if (_pathPublications.Count > 4096) QueueRefresh();
        });
    }

    // Queues another read of configs a full read found locked (see RetryLockedFile).
    private void RetryLockedFiles(HashSet<string> paths)
    {
        if (paths.Count == 0) return;
        var givenUp = new List<string>();
        lock (_stateGate)
        {
            var queued = false;
            foreach (var path in paths)
            {
                if (RetryLockedFile(path)) queued = true;
                else givenUp.Add(path);
            }
            if (queued && !_disposed) ScheduleChanges();
        }
        // Locked files aren't reported while they are read again (see ConfigReadDiagnostics.Report), so report the ones given up on.
        foreach (var path in givenUp)
            ConfigReadDiagnostics.Report(path, new IOException($"The file stayed locked by another process: '{path}'.", unchecked((int)0x80070020)));
    }

    // Another process kept the file locked past the read's retry budget. Read it again a little later (a few times at most),
    // so its final content is picked up even if no further change event arrives once the lock is released.
    private bool RetryLockedFile(string path)
    {
        lock (_stateGate)
        {
            if (_disposed) return true;
            _lockedRetries.TryGetValue(path, out var attempts);
            if (attempts >= MaxLockedRetries) { _lockedRetries.Remove(path); return false; }
            _lockedRetries[path] = attempts + 1;
            _pendingPaths.Add(path);
            return true;
        }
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
            _pendingPaths.Clear();
            _pathPublications.Clear();
            _lockedRetries.Clear();
            _refreshPending = false;
        }
        _changeTimer?.Dispose();
        foreach (var watcher in watchers) watcher.Dispose();
    }
}
