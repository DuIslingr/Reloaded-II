using Reloaded.Mod.Installer.DependencyInstaller;
using Reloaded.Mod.Launcher.Lib.Utility;
using Actions = Reloaded.Mod.Launcher.Lib.Static.Actions;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class SelfUpdateRuntimePreparationTests : IDisposable
{
    private readonly SynchronizationContext _previous = Actions.SynchronizationContext;
    private readonly DispatcherCompletionTests.QueuedContext _context = new();
    public SelfUpdateRuntimePreparationTests() => Actions.SynchronizationContext = _context;
    public void Dispose() => Actions.SynchronizationContext = _previous;
    private static HashSet<MissingDependency> Missing() => new() { new MissingDependency { Url = "https://example.invalid/never-downloaded" } };

    [Fact]
    public async Task DetectionAndInstallationLeaveDispatcherResponsiveAndApplyWaitsForCompletion()
    {
        var found = new TaskCompletionSource<HashSet<MissingDependency>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notified = false; string folder = null;
        var preparation = SelfUpdateRuntimePreparation.PrepareAsync(
            () => { Assert.Null(SynchronizationContext.Current); finderStarted.SetResult(); return found.Task; },
            () => notified = true,
            (_, path) => { Assert.Null(SynchronizationContext.Current); Assert.True(notified); folder = path; Assert.True(Directory.Exists(path)); installerStarted.SetResult(); return installed.Task; });
        await finderStarted.Task.WaitAsync(TimeSpan.FromSeconds(3)); Assert.False(preparation.IsCompleted);
        var heartbeat = 0; _context.Post(_ => heartbeat++, null); _context.RunOne(); Assert.Equal(1, heartbeat);
        found.SetResult(Missing()); await WaitForPost(); Assert.False(notified); _context.RunOne();
        await installerStarted.Task.WaitAsync(TimeSpan.FromSeconds(3)); Assert.False(preparation.IsCompleted);
        _context.Post(_ => heartbeat++, null); _context.RunOne(); Assert.Equal(2, heartbeat);
        installed.SetResult(); await preparation; Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task NoMissingRuntimeDoesNotPromptOrInstall()
    {
        await SelfUpdateRuntimePreparation.PrepareAsync(() => Task.FromResult(new HashSet<MissingDependency>()),
            () => throw new Exception("unexpected prompt"), (_, _) => throw new Exception("unexpected install"));
        Assert.Equal(0, _context.Count);
    }

    [Fact]
    public async Task PromptFailureDoesNotStartInstallation()
    {
        var expected = new IOException("Owned prompt failure");
        var task = SelfUpdateRuntimePreparation.PrepareAsync(() => Task.FromResult(Missing()), () => throw expected,
            (_, _) => throw new Exception("unexpected install"));
        await WaitForPost(); _context.RunOne();
        Assert.Same(expected, await Assert.ThrowsAsync<IOException>(() => task));
    }

    [Fact]
    public async Task InstallFailureIsPropagatedAfterTemporaryFilesAreRemoved()
    {
        string folder = null; var expected = new IOException("Owned installation failure");
        var task = SelfUpdateRuntimePreparation.PrepareAsync(() => Task.FromResult(Missing()), () => { },
            (_, path) => { folder = path; File.WriteAllText(Path.Combine(path, "owned.tmp"), "test"); return Task.FromException(expected); });
        await WaitForPost(); _context.RunOne();
        Assert.Same(expected, await Assert.ThrowsAsync<IOException>(() => task)); Assert.False(Directory.Exists(folder));
    }

    private async Task WaitForPost()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (_context.Count == 0) await Task.Delay(10, timeout.Token);
    }
}
