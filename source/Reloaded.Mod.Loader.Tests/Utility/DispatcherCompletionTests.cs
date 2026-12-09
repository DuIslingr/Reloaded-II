using Reloaded.Mod.Launcher.Lib.Utility;
using Actions = Reloaded.Mod.Launcher.Lib.Static.Actions;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class DispatcherCompletionTests : IDisposable
{
    private readonly SynchronizationContext _original = Actions.SynchronizationContext;
    private readonly QueuedContext _context = new();
    public DispatcherCompletionTests() => Actions.SynchronizationContext = _context;
    public void Dispose() => Actions.SynchronizationContext = _original;

    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    public async Task ValueTypeWaitsForPostedCallback(int result)
    {
        var calls = 0;
        var task = ActionWrappers.ExecuteWithApplicationDispatcherAsync(() => { calls++; return result; });
        Assert.False(task.IsCompleted); Assert.Equal(0, calls);
        _context.RunOne(); Assert.Equal(result, await task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NullReferenceResultCompletes()
    {
        var task = ActionWrappers.ExecuteWithApplicationDispatcherAsync<string?>(() => null);
        Assert.False(task.IsCompleted); _context.RunOne();
        Assert.Null(await task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task DefaultNullableValueCompletes()
    {
        var task = ActionWrappers.ExecuteWithApplicationDispatcherAsync<int?>(() => null);
        _context.RunOne(); Assert.Null(await task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task FalseResultCompletes()
    {
        var task = ActionWrappers.ExecuteWithApplicationDispatcherAsync(() => false);
        Assert.False(task.IsCompleted); _context.RunOne(); Assert.False(await task);
    }

    [Fact]
    public async Task CallbackFailurePropagatesOriginalException()
    {
        var expected = new InvalidOperationException("owned callback failure");
        var task = ActionWrappers.ExecuteWithApplicationDispatcherAsync<int>(() => throw expected);
        _context.RunOne();
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() => task));
    }

    [Fact]
    public async Task PostingFailurePropagates()
    {
        Actions.SynchronizationContext = new ThrowingContext();
        var task = ActionWrappers.ExecuteWithApplicationDispatcherAsync(() => 42);
        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
    }

    [Fact]
    public async Task ActionTaskWaitsAndObservesErrors()
    {
        var called = false;
        var task = ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(() => called = true);
        Assert.False(task.IsCompleted); Assert.False(called);
        _context.RunOne(); await task; Assert.True(called);
        task = ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(() => throw new IOException("owned action failure"));
        _context.RunOne(); await Assert.ThrowsAsync<IOException>(() => task);
    }

    internal sealed class QueuedContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _queue = new();
        public int Count => _queue.Count;
        public override void Post(SendOrPostCallback callback, object? state) => _queue.Enqueue(() => callback(state));
        public void RunOne() { Assert.True(_queue.TryDequeue(out var action)); action(); }
    }
    private sealed class ThrowingContext : SynchronizationContext
    { public override void Post(SendOrPostCallback callback, object? state) => throw new InvalidOperationException("owned posting failure"); }
}
