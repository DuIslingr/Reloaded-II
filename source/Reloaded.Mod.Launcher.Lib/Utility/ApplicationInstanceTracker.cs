namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>Maintains owned process objects for one application. Returned instance snapshots borrow those objects.</summary>
public class ApplicationInstanceTracker : IDisposable
{
    public event ProcessesChanged OnProcessesChanged = processes => { };
    private readonly object _gate = new();
    private readonly Dictionary<int, Process> _processes = new();
    private readonly string _applicationPath;
    private readonly IProcessWatcher? _processWatcher;
    private readonly Func<Process, string> _pathOf;
    private readonly Func<int, Process> _openProcess;
    private bool _disposed;

    public ApplicationInstanceTracker(string applicationPath, CancellationToken token = default)
        : this(applicationPath, null, Process.GetProcesses, process => process.GetExecutablePath(), Process.GetProcessById, token) { }

    internal ApplicationInstanceTracker(string applicationPath, IProcessWatcher? watcher, Func<Process[]> enumerate,
        Func<Process, string> pathOf, Func<int, Process> openProcess, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(applicationPath)) throw new ArgumentException(Resources.ErrorPathNullOrEmpty.Get());
        _applicationPath = Path.GetFullPath(applicationPath);
        _pathOf = pathOf;
        _openProcess = openProcess;
        if (token.IsCancellationRequested) return;
        _processWatcher = watcher ?? IoC.GetConstant<IProcessWatcher>();
        // Subscribe first so a process arriving during the initial scan cannot be lost.
        _processWatcher.OnNewProcess += ProcessWatcherOnOnNewProcess;
        _processWatcher.OnRemovedProcess += ProcessWatcherOnOnRemovedProcess;
        try
        {
            foreach (var process in enumerate())
            {
                var retained = false;
                try { if (!token.IsCancellationRequested && Matches(process)) retained = Retain(process); }
                catch (Exception) { /* Exited or inaccessible process. */ }
                finally { if (!retained) process.Dispose(); }
            }
            if (token.IsCancellationRequested) Dispose();
        }
        catch { Dispose(); throw; }
    }

    ~ApplicationInstanceTracker() => Dispose();

    public void Dispose()
    {
        Process[] owned;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            owned = _processes.Values.ToArray();
            _processes.Clear();
        }
        if (_processWatcher != null)
        {
            _processWatcher.OnNewProcess -= ProcessWatcherOnOnNewProcess;
            _processWatcher.OnRemovedProcess -= ProcessWatcherOnOnRemovedProcess;
        }
        foreach (var process in owned) process.Dispose();
        GC.SuppressFinalize(this);
    }

    private bool Matches(Process process) => string.Equals(Path.GetFullPath(_pathOf(process)), _applicationPath, StringComparison.OrdinalIgnoreCase);
    private bool Retain(Process process)
    {
        lock (_gate)
        {
            if (_disposed || _processes.ContainsKey(process.Id)) return false;
            // The exit notification for a process that ended before this point has already been
            // handled (and ignored); adding it now would leave a stale entry until disposal.
            if (HasExited(process)) return false;
            _processes.Add(process.Id, process);
            return true;
        }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (Exception) { return false; } // No query access (e.g. elevated target): keep tracking it as before.
    }

    /// <summary>Returns one materialized snapshot of Reloaded processes for all registered apps. The caller owns and must dispose the returned processes.</summary>
    public static bool GetAllProcesses(out IEnumerable<Process> processes)
    {
        var paths = ApplicationConfig.GetAllApplications().Select(ApplicationConfig.GetAbsoluteAppLocation);
        var found = FindReloadedProcesses(paths, Process.GetProcesses, process => process.GetExecutablePath(), ReloadedMappedFile.Exists);
        processes = found;
        return found.Count > 0;
    }

    internal static List<Process> FindReloadedProcesses(IEnumerable<string> applicationPaths, Func<Process[]> enumerate,
        Func<Process, string> pathOf, Func<int, bool> isReloaded)
    {
        var paths = new HashSet<string>(applicationPaths.Where(path => !string.IsNullOrEmpty(path)).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var found = new List<Process>();
        if (paths.Count == 0) return found;
        var ids = new HashSet<int>();
        foreach (var process in enumerate())
        {
            var retained = false;
            try
            {
                if (paths.Contains(Path.GetFullPath(pathOf(process))) && isReloaded(process.Id) && ids.Add(process.Id))
                { found.Add(process); retained = true; }
            }
            catch (Exception) { /* Exited or inaccessible process. */ }
            finally { if (!retained) process.Dispose(); }
        }
        return found;
    }

    /// <summary>Returns borrowed process objects, valid until removal or tracker disposal. Membership is copied under the state lock.</summary>
    public ProcessCollection GetProcesses(CancellationToken token = default)
    {
        lock (_gate)
        {
            var result = ProcessCollection.GetEmpty(_processes.Count);
            if (_disposed) return result;
            foreach (var process in _processes.Values)
            {
                if (token.IsCancellationRequested) break;
                if (ReloadedMappedFile.Exists(process.Id)) result.ReloadedProcesses.Add(process);
                else result.NonReloadedProcesses.Add(process);
            }
            return result;
        }
    }

    private void RaiseOnProcessesChanged()
    {
        Process[] snapshot;
        lock (_gate) { if (_disposed) return; snapshot = _processes.Values.ToArray(); }
        OnProcessesChanged(snapshot);
    }
    private void ProcessWatcherOnOnRemovedProcess(int id)
    {
        Process? removed;
        lock (_gate) { if (_disposed || !_processes.Remove(id, out removed)) return; }
        try { RaiseOnProcessesChanged(); }
        finally { removed.Dispose(); }
    }
    private void ProcessWatcherOnOnNewProcess(Process borrowed)
    {
        lock (_gate) { if (_disposed) return; }
        Process? owned = null;
        try
        {
            if (!Matches(borrowed)) return;
            owned = _openProcess(borrowed.Id);
            if (!Matches(owned) || !Retain(owned)) return;
            owned = null; // Tracker now owns it; event publisher keeps its own object.
            RaiseOnProcessesChanged();
        }
        catch (Exception) { /* Process exited during discovery. */ }
        finally { owned?.Dispose(); }
    }
}

/// <summary>
/// Executed when the list of running processes on the system changes.
/// </summary>
public delegate void ProcessesChanged(Process[]? newProcesses);

/// <summary>
/// Stores a list of Reloaded and non-Reloaded processes.
/// </summary>
public struct ProcessCollection
{
    /// <summary>
    /// List of processes where Reloaded is loaded.
    /// </summary>
    public List<Process> ReloadedProcesses;

    /// <summary>
    /// List of processes where Reloaded is not loaded.
    /// </summary>
    public List<Process> NonReloadedProcesses;

    /// <summary/>
    public ProcessCollection(List<Process> reloadedProcesses, List<Process> nonReloadedProcesses)
    {
        ReloadedProcesses = reloadedProcesses;
        NonReloadedProcesses = nonReloadedProcesses;
    }

    /// <summary>
    /// Returns an empty collection of processes.
    /// </summary>
    /// <param name="maxSize">Size of the underlying containers.</param>
    public static ProcessCollection GetEmpty(int maxSize = 0)
    {
        return new ProcessCollection(new List<Process>(maxSize), new List<Process>(maxSize));
    }
}
