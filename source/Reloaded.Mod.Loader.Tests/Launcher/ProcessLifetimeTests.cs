using System.Diagnostics;
using Reloaded.Mod.Launcher.Lib.Utility;
using Reloaded.Mod.Launcher.Lib.Utility.Interfaces;

namespace Reloaded.Mod.Loader.Tests.Launcher;

public class ProcessLifetimeTests
{
    private static readonly string AppPath = Path.GetFullPath("owned-app.exe");
    private static Process Open() => Process.GetProcessById(System.Environment.ProcessId);

    [Fact]
    public void InitialScanClosesRejectedAndDuplicateObjectsAndOwnsMatchUntilDispose()
    {
        var match = Open(); var duplicate = Open(); var rejected = Open(); var inaccessible = Open();
        var handles = new[] { match.SafeHandle, duplicate.SafeHandle, rejected.SafeHandle, inaccessible.SafeHandle };
        var watcher = new Watcher();
        using var tracker = new ApplicationInstanceTracker(AppPath, watcher, () => new[] { match, duplicate, rejected, inaccessible },
            p => ReferenceEquals(p, inaccessible) ? throw new InvalidOperationException() : ReferenceEquals(p, rejected) ? AppPath + ".other" : AppPath, _ => Open());
        Assert.False(handles[0].IsClosed);
        Assert.All(handles.Skip(1), handle => Assert.True(handle.IsClosed));
        Assert.Equal(1, watcher.Subscribers);
        tracker.Dispose(); tracker.Dispose();
        Assert.True(handles[0].IsClosed); Assert.Equal(0, watcher.Subscribers);
        Assert.Empty(tracker.GetProcesses().NonReloadedProcesses);
    }

    [Fact]
    public void PreCancellationDoesNotEnumerateOrSubscribe()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); var watcher = new Watcher();
        using var tracker = new ApplicationInstanceTracker(AppPath, watcher, () => throw new Exception("must not enumerate"), _ => AppPath, _ => Open(), cancel.Token);
        Assert.Equal(0, watcher.Subscribers);
    }

    [Fact]
    public void CancellationDuringScanClosesEntireSnapshotAndUnsubscribes()
    {
        using var cancel = new CancellationTokenSource(); var watcher = new Watcher();
        var processes = Enumerable.Range(0, 4).Select(_ => Open()).ToArray();
        var handles = processes.Select(p => p.SafeHandle).ToArray(); var count = 0;
        using var tracker = new ApplicationInstanceTracker(AppPath, watcher, () => processes,
            _ => { if (++count == 2) cancel.Cancel(); return AppPath; }, _ => Open(), cancel.Token);
        Assert.All(handles, handle => Assert.True(handle.IsClosed)); Assert.Equal(0, watcher.Subscribers);
    }

    [Fact]
    public void ArrivalDuringScanIsRetainedWithIndependentOwnershipAndRemovalClosesIt()
    {
        var watcher = new Watcher(); using var borrowed = Open(); var borrowedHandle = borrowed.SafeHandle;
        var clones = new List<Process>(); var handles = new List<Microsoft.Win32.SafeHandles.SafeProcessHandle>();
        Process Clone(int _) { var p = Open(); clones.Add(p); handles.Add(p.SafeHandle); return p; }
        using var tracker = new ApplicationInstanceTracker(AppPath, watcher, () => { watcher.Add(borrowed); return Array.Empty<Process>(); }, _ => AppPath, Clone);
        watcher.Add(borrowed);
        Assert.Equal(2, clones.Count); Assert.False(handles[0].IsClosed); Assert.True(handles[1].IsClosed);
        Assert.False(borrowedHandle.IsClosed);
        watcher.Remove(borrowed.Id); Assert.True(handles[0].IsClosed); Assert.False(borrowedHandle.IsClosed);
        tracker.Dispose(); watcher.Add(borrowed); Assert.Equal(2, clones.Count);
    }

    [Fact]
    public void SnapshotScansOnceForMultipleAppsAndReturnsOnlyOwnedUniqueMatches()
    {
        var match = Open(); var duplicate = Open(); var rejected = Open(); var inaccessible = Open();
        var handles = new[] { match.SafeHandle, duplicate.SafeHandle, rejected.SafeHandle, inaccessible.SafeHandle }; var scans = 0;
        var found = ApplicationInstanceTracker.FindReloadedProcesses(new[] { AppPath, AppPath.ToUpperInvariant(), AppPath + ".other" },
            () => { scans++; return new[] { match, duplicate, rejected, inaccessible }; },
            p => ReferenceEquals(p, inaccessible) ? throw new InvalidOperationException() : ReferenceEquals(p, rejected) ? AppPath + ".missing" : AppPath, _ => true);
        try { Assert.Same(match, Assert.Single(found)); Assert.Equal(1, scans); Assert.False(handles[0].IsClosed); Assert.All(handles.Skip(1), h => Assert.True(h.IsClosed)); }
        finally { foreach (var p in found) p.Dispose(); }
        Assert.True(handles[0].IsClosed);
    }

    [Fact]
    public void SnapshotSkipsEnumerationWithoutAppsAndClosesUnmappedProcesses()
    {
        Assert.Empty(ApplicationInstanceTracker.FindReloadedProcesses(Array.Empty<string>(), () => throw new Exception("must not enumerate"), _ => AppPath, _ => true));
        var process = Open(); var handle = process.SafeHandle;
        Assert.Empty(ApplicationInstanceTracker.FindReloadedProcesses(new[] { AppPath }, () => new[] { process }, _ => AppPath, _ => false));
        Assert.True(handle.IsClosed);
    }

    [Fact]
    public void ProcessThatExitedBeforeRetainIsNotTracked()
    {
        var exited = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;
        exited.WaitForExit();
        var watcher = new Watcher();
        using var tracker = new ApplicationInstanceTracker(AppPath, watcher, () => new[] { Open(), exited }, _ => AppPath, _ => Open());
        var tracked = tracker.GetProcesses();
        var process = Assert.Single(tracked.NonReloadedProcesses.Concat(tracked.ReloadedProcesses));
        Assert.Equal(System.Environment.ProcessId, process.Id);
    }

    [Fact]
    public void ThrowingSubscriberDoesNotSkipOthersOrEscape()
    {
        var removed = new List<int>(); var arrived = 0;
        ProcessExited onRemoved = _ => throw new InvalidOperationException();
        onRemoved += id => removed.Add(id);
        ProcessWatcher.Events.RaiseRemovedProcess(onRemoved, 42);
        Assert.Equal(new[] { 42 }, removed);

        ProcessArrived onArrived = _ => throw new InvalidOperationException();
        onArrived += _ => arrived++;
        using var process = Open();
        ProcessWatcher.Events.RaiseNewProcess(onArrived, process);
        Assert.Equal(1, arrived);
    }

    private sealed class Watcher : IProcessWatcher
    {
        private ProcessArrived? _arrived;
        public int Subscribers => _arrived?.GetInvocationList().Length ?? 0;
        public event ProcessArrived OnNewProcess { add => _arrived += value; remove => _arrived -= value; }
        public event ProcessExited? OnRemovedProcess;
        public void Add(Process process) => _arrived?.Invoke(process);
        public void Remove(int id) => OnRemovedProcess?.Invoke(id);
        public void Dispose() { }
    }
}
