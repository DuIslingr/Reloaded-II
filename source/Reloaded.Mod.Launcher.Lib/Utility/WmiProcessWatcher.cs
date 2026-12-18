namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>
/// Utility class that provides events for when processes start up and/or shut down using WMI.
/// </summary>
public class WmiProcessWatcher : ObservableObject, IProcessWatcher
{
    private const string WmiProcessidName = "ProcessID";

    /// <inheritdoc />
    public event ProcessArrived OnNewProcess     = _   => { };

    /// <inheritdoc />
    public event ProcessExited  OnRemovedProcess = _ => { };

    private const int MaxRestarts = 3;

    private readonly ManagementEventWatcher _startWatcher;
    private readonly ManagementEventWatcher _stopWatcher;
    private readonly object _stateLock = new();
    private bool _disposed;
    private int _restarts;
    private bool _usingFallback;
    private readonly HashSet<ManagementEventWatcher> _recovering = new();

    /// <inheritdoc />
    public WmiProcessWatcher()
    {
        // Populate bindings.
        _startWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace"));
        _stopWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_ProcessStopTrace"));
        _startWatcher.EventArrived += ApplicationLaunched;
        _stopWatcher.EventArrived += ApplicationExited;
        _startWatcher.Stopped += WatcherStopped;
        _stopWatcher.Stopped += WatcherStopped;
        _startWatcher.Start();
        _stopWatcher.Start();
    }

    /// <inheritdoc />
    ~WmiProcessWatcher() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        bool usingFallback;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            usingFallback = _usingFallback;
        }

        if (usingFallback)
        {
            ProcessWatcher.Instance.OnNewProcess -= FallbackNewProcess;
            ProcessWatcher.Instance.OnRemovedProcess -= FallbackRemovedProcess;
        }

        _startWatcher.Stopped -= WatcherStopped;
        _stopWatcher.Stopped -= WatcherStopped;
        _startWatcher.EventArrived -= ApplicationLaunched;
        _stopWatcher.EventArrived -= ApplicationExited;

        // Stop can throw; clean up each watcher regardless of the other.
        ActionWrappers.TryCatchDiscard(_startWatcher.Stop);
        ActionWrappers.TryCatchDiscard(_stopWatcher.Stop);
        ActionWrappers.TryCatchDiscard(_startWatcher.Dispose);
        ActionWrappers.TryCatchDiscard(_stopWatcher.Dispose);
        GC.SuppressFinalize(this);
    }
    
    private void ApplicationLaunched(object sender, EventArrivedEventArgs e)
    {
        ActionWrappers.TryCatchDiscard(() =>
        {
            var processId = Convert.ToInt32(e.NewEvent.Properties[WmiProcessidName].Value);
            using var process = Process.GetProcessById(processId);
            ProcessWatcher.Events.RaiseNewProcess(OnNewProcess, process);
        });
    }

    private void ApplicationExited(object sender, EventArrivedEventArgs e)
    {
        ActionWrappers.TryCatchDiscard(() =>
        {
            int processId = Convert.ToInt32(e.NewEvent.Properties[WmiProcessidName].Value);
            ProcessWatcher.Events.RaiseRemovedProcess(OnRemovedProcess, processId);
        });
    }

    // WMI can cancel a subscription (e.g. when the WMI service restarts). Nothing would be reported after
    // that and IProcessWatcher.Get caches this instance, so restart it, or switch to polling if that fails.
    // This runs inside WMI's status callback, which must not cancel or restart subscriptions, so only queue it here.
    private void WatcherStopped(object sender, StoppedEventArgs e)
    {
        var watcher = (ManagementEventWatcher)sender;
        lock (_stateLock)
        {
            if (_disposed || _usingFallback || !_recovering.Add(watcher)) return;
        }

        ThreadPool.QueueUserWorkItem(_ => Recover(watcher));
    }

    private void Recover(ManagementEventWatcher watcher)
    {
        lock (_stateLock)
        {
            try
            {
                if (_disposed || _usingFallback) return;
                if (_restarts++ < MaxRestarts)
                {
                    try
                    {
                        watcher.Start();
                        return;
                    }
                    catch (Exception) { /* Fall back below. */ }
                }

                _usingFallback = true;
                _startWatcher.Stopped -= WatcherStopped;
                _stopWatcher.Stopped -= WatcherStopped;
                ActionWrappers.TryCatchDiscard(_startWatcher.Stop);
                ActionWrappers.TryCatchDiscard(_stopWatcher.Stop);
                ProcessWatcher.Instance.OnNewProcess += FallbackNewProcess;
                ProcessWatcher.Instance.OnRemovedProcess += FallbackRemovedProcess;
            }
            finally
            {
                // Removed last: a Stopped raised for the old subscription while restarting is ignored.
                _recovering.Remove(watcher);
            }
        }
    }

    private void FallbackNewProcess(Process process) => ProcessWatcher.Events.RaiseNewProcess(OnNewProcess, process);
    private void FallbackRemovedProcess(int processId) => ProcessWatcher.Events.RaiseRemovedProcess(OnRemovedProcess, processId);
}
