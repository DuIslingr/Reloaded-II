using Moq;
using Reloaded.Mod.Launcher.Lib.Utility;
using Reloaded.Mod.Loader.Update.Interfaces;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class ProtocolModImportTests
{
    private static readonly LoaderConfig Config = new() { ModConfigDirectory = Path.Combine(Path.GetTempPath(), "reloaded-no-writes") };

    [Fact]
    public async Task DownloadAndDependencyResolutionAreAwaitedInOrder()
    {
        var downloaded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var package = Package(_ => downloaded.Task);
        var import = ProtocolModImport.DownloadAndResolveAsync(package.Object, Config, _ => false,
            _ => { resolveStarted.SetResult(); return resolved.Task; }, default);
        Assert.False(import.IsCompleted); Assert.False(resolveStarted.Task.IsCompleted);
        downloaded.SetResult("owned-download"); await resolveStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(import.IsCompleted); resolved.SetResult(); Assert.True(await import);
    }

    [Fact]
    public async Task ClosingProgressCancelsWithoutResolvingOrReportingCompletion()
    {
        var stopped = false; var resolved = false;
        var package = Package(async token => { try { await Task.Delay(Timeout.Infinite, token); return ""; } finally { stopped = true; } });
        Assert.False(await ProtocolModImport.DownloadAndResolveAsync(package.Object, Config,
            model => { model.DownloadToken.Cancel(); return false; }, _ => { resolved = true; return Task.CompletedTask; }, default));
        Assert.True(stopped); Assert.False(resolved);
    }

    [Fact]
    public async Task DialogFailureWaitsForDownloadCleanupAndPreservesTheError()
    {
        var stopped = false; var expected = new InvalidDataException("Owned dialog failure");
        var package = Package(async token => { try { await Task.Delay(Timeout.Infinite, token); return ""; } finally { stopped = true; } });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ProtocolModImport.DownloadAndResolveAsync(package.Object, Config,
            _ => throw expected, _ => Task.CompletedTask, default));
        Assert.Same(expected, error); Assert.True(stopped);
    }

    [Fact]
    public async Task ExternalCancellationReachesTheDownload()
    {
        using var cancel = new CancellationTokenSource();
        var package = Package(async token => { await Task.Delay(Timeout.Infinite, token); return ""; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProtocolModImport.DownloadAndResolveAsync(package.Object, Config,
            _ => { cancel.Cancel(); return false; }, _ => Task.CompletedTask, cancel.Token));
    }

    [Fact]
    public async Task PreCancellationDoesNotStartThePackage()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); var calls = 0;
        var package = Package(_ => { calls++; return Task.FromResult("owned"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProtocolModImport.DownloadAndResolveAsync(package.Object, Config, _ => false, _ => Task.CompletedTask, cancel.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task EmptyCancelledDownloadDoesNotResolveDependencies()
    {
        var resolved = false;
        Assert.False(await ProtocolModImport.DownloadAndResolveAsync(Package(_ => Task.FromResult("")).Object, Config, _ => false,
            _ => { resolved = true; return Task.CompletedTask; }, default));
        Assert.False(resolved);
    }

    private static Mock<IDownloadablePackage> Package(Func<CancellationToken, Task<string>> download)
    {
        var package = new Mock<IDownloadablePackage>();
        package.Setup(p => p.DownloadAsync(It.IsAny<string>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns((string path, IProgress<double> progress, CancellationToken token) => download(token));
        return package;
    }
}
