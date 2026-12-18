using System.Net.Http;
using LauncherUpdate = Reloaded.Mod.Launcher.Lib.Update;
using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class ConnectivityTests
{
    private static readonly string[] Urls = { "https://one.invalid/", "https://two.invalid/" };
    private static Task<bool> Check(HttpClient client, CancellationToken token = default, int milliseconds = 1000) =>
        ConnectivityProbe.CheckAsync(client, Urls, TimeSpan.FromMilliseconds(milliseconds), token);

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task OnlySuccessfulStatusCountsAsReachable(HttpStatusCode status, bool expected)
    {
        using var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(status)));
        using var client = new HttpClient(handler);
        Assert.Equal(expected, await Check(client));
    }

    [Fact]
    public async Task FailedEndpointsReturnFalseWithoutThrowing()
    {
        using var handler = new Handler((_, _) => throw new HttpRequestException("owned failure"));
        using var client = new HttpClient(handler);
        Assert.False(await Check(client));
    }

    [Fact]
    public async Task ProbesRunConcurrentlyAndFirstSuccessDoesNotWaitForOtherEndpoints()
    {
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        using var handler = new Handler((_, token) =>
        {
            if (Interlocked.Increment(ref started) == 2) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            return gate.Task;
        });
        using var client = new HttpClient(handler);
        try { Assert.True(await Check(client).WaitAsync(TimeSpan.FromSeconds(5))); Assert.Equal(2, started); }
        finally { gate.TrySetResult(new HttpResponseMessage(HttpStatusCode.BadGateway)); }
    }

    [Fact]
    public async Task DeadlineReturnsEvenWhenAHandlerIgnoresCancellationAndDisposesLateResponse()
    {
        // Each probe gets its own late response, so both must be shown to be disposed.
        var gates = Enumerable.Range(0, Urls.Length).Select(_ => new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var disposed = Enumerable.Range(0, Urls.Length).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var call = -1;
        using var handler = new Handler((_, _) => gates[Interlocked.Increment(ref call)].Task);
        using var client = new HttpClient(handler);
        try { Assert.False(await Check(client, milliseconds: 30).WaitAsync(TimeSpan.FromSeconds(5))); }
        finally
        {
            for (var i = 0; i < gates.Length; i++)
                gates[i].TrySetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new TrackedContent(disposed[i]) });
        }
        await Task.WhenAll(disposed.Select(d => d.Task)).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        using var cancel = new CancellationTokenSource();
        using var handler = new Handler(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new(HttpStatusCode.OK); });
        using var client = new HttpClient(handler);
        var task = Check(client, cancel.Token); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task PreCancellationStartsNoRequests()
    {
        var calls = 0;
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        using var handler = new Handler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(client, cancel.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void AdvisoryOfflineSwitchRemainsWritable()
    {
        var prior = LauncherUpdate.HasInternetConnection;
        try { LauncherUpdate.HasInternetConnection = false; Assert.False(LauncherUpdate.HasInternetConnection); }
        finally { LauncherUpdate.HasInternetConnection = prior; }
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
        public Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => _send = send;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => _send(request, token);
    }
    private sealed class TrackedContent : ByteArrayContent
    {
        private readonly TaskCompletionSource _disposed;
        public TrackedContent(TaskCompletionSource disposed) : base(Array.Empty<byte>()) => _disposed = disposed;
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) _disposed.TrySetResult(); }
    }
}
