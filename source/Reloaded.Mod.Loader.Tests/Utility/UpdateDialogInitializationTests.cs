using Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog;
using Actions = Reloaded.Mod.Launcher.Lib.Static.Actions;
using Notes = Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog.ModLoaderUpdateDialogViewModel.ReleaseInfo;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class UpdateDialogInitializationTests : IDisposable
{
    private readonly SynchronizationContext _original = Actions.SynchronizationContext;
    private readonly DispatcherCompletionTests.QueuedContext _owner = new();
    public UpdateDialogInitializationTests() => Actions.SynchronizationContext = _owner;
    public void Dispose() => Actions.SynchronizationContext = _original;
    private static ModLoaderUpdateDialogViewModel Create() => new(null!, NuGetVersion.Parse("1.2.3"));

    [Fact]
    public void ConstructionDoesNotRequireReleaseMetadata()
    {
        var model = Create();
        Assert.Equal("1.2.3", model.NewVersion); Assert.Null(model.ReleaseUrl);
        Assert.True(model.CanStartUpdate); Assert.NotNull(model.ReleaseText);
    }

    [Fact]
    public async Task PendingFetchLeavesOwnerResponsiveAndPublishesOnlyWhenDispatched()
    {
        var model = Create();
        var gate = new TaskCompletionSource<Notes?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = model.LoadReleaseInfoAsync(_ => gate.Task, TimeSpan.FromSeconds(5));
        var heartbeat = false; _owner.Post(_ => heartbeat = true, null); _owner.RunOne();
        Assert.True(heartbeat); Assert.False(task.IsCompleted); Assert.Null(model.ReleaseUrl);
        gate.SetResult(new Notes("https://example.invalid/release", "owned notes"));
        await UntilPosted();
        Assert.False(task.IsCompleted); Assert.Null(model.ReleaseUrl);
        _owner.RunOne(); await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("owned notes", model.ReleaseText); Assert.Equal("https://example.invalid/release", model.ReleaseUrl);
    }

    [Fact]
    public async Task FetchFailureRetainsFallbackText()
    {
        var model = Create(); var fallback = model.ReleaseText;
        await model.LoadReleaseInfoAsync(_ => throw new IOException("owned metadata failure"), TimeSpan.FromSeconds(1));
        Assert.Equal(fallback, model.ReleaseText); Assert.Null(model.ReleaseUrl); Assert.Equal(0, _owner.Count);
    }

    [Fact]
    public async Task DeadlinePreventsLateMetadataPublication()
    {
        var model = Create();
        var gate = new TaskCompletionSource<Notes?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { await model.LoadReleaseInfoAsync(_ => gate.Task, TimeSpan.FromMilliseconds(30)).WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { gate.TrySetResult(new Notes("late", "late")); }
        await Task.Delay(100);
        Assert.Null(model.ReleaseUrl); Assert.Equal(0, _owner.Count);
    }

    [Fact]
    public async Task ClosingAfterPostingCancelsAndDoesNotMutateTheModel()
    {
        var model = Create(); using var cancel = new CancellationTokenSource();
        var task = model.LoadReleaseInfoAsync(_ => Task.FromResult<Notes?>(new Notes("late", "late")), TimeSpan.FromSeconds(5), cancel.Token);
        await UntilPosted(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        _owner.RunOne(); Assert.Null(model.ReleaseUrl);
    }

    [Fact]
    public async Task CallerCancellationWhileFetchingPropagates()
    {
        var model = Create(); using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = model.LoadReleaseInfoAsync(async token =>
        {
            started.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return null;
        }, TimeSpan.FromSeconds(5), cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, _owner.Count);
    }

    [Fact]
    public async Task PreCancellationStartsNoFetch()
    {
        var model = Create(); using var cancel = new CancellationTokenSource(); cancel.Cancel(); var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.LoadReleaseInfoAsync(_ =>
        {
            calls++; return Task.FromResult<Notes?>(null);
        }, TimeSpan.FromSeconds(5), cancel.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task MissingReleaseKeepsTheFallback()
    {
        var model = Create(); var fallback = model.ReleaseText;
        await model.LoadReleaseInfoAsync(_ => Task.FromResult<Notes?>(null), TimeSpan.FromSeconds(1));
        Assert.Equal(fallback, model.ReleaseText); Assert.Equal(0, _owner.Count);
    }

    private async Task UntilPosted()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (_owner.Count == 0) await Task.Delay(10, timeout.Token);
    }
}
