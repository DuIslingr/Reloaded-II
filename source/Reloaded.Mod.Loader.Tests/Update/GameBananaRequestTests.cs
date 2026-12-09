using System.Collections.Concurrent;
using System.Net.Http;
using System.Reflection;
using Reloaded.Mod.Loader.Update.Providers.GameBanana;
using Reloaded.Mod.Loader.Update.Utilities;
using Xunit.Abstractions;

namespace Reloaded.Mod.Loader.Tests.Update;

public class GameBananaRequestTests
{
    private readonly ITestOutputHelper _output;
    public GameBananaRequestTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(50, 0, 1, 1)]
    [InlineData(500, 0, 1, 10)]
    [InlineData(500, 500, 11, 10)]
    public async Task LargePagesFetchOnlyTheRequestedBackendPages(int take, int skip, int firstPage, int pages)
    {
        using var handler = new RecordingHandler(); using var clients = new ClientScope(handler);
        await new GameBananaPackageProvider(123).SearchAsync("", skip, take);
        _output.WriteLine("RELOADED_GB_REQUESTS " + JsonSerializer.Serialize(new { take, skip, requests = handler.Requests.Count, peakConcurrency = handler.Peak, pagesRequested = handler.Requests.Select(request => Query(request, "_nPage")).Distinct().Order().ToArray() }));
        Assert.Equal(pages * 3, handler.Requests.Count);
        Assert.InRange(handler.Peak, 1, 4);
        foreach (var category in new[] { "Mod", "Sound", "Wip" })
        {
            var actual = handler.Requests.Where(request => request.AbsolutePath.Contains('/' + category + '/')).Select(request => Query(request, "_nPage")).Order().ToArray();
            Assert.Equal(Enumerable.Range(firstPage, pages), actual);
        }
    }

    [Fact]
    public async Task PreCancellationDoesNotContactAnyCategory()
    {
        using var handler = new RecordingHandler(); using var clients = new ClientScope(handler);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GameBananaPackageProvider(123).SearchAsync("", token: cancel.Token));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task CancellationStopsInFlightAndQueuedRequests()
    {
        using var handler = new RecordingHandler { Delay = TimeSpan.FromSeconds(30) }; using var clients = new ClientScope(handler);
        using var cancel = new CancellationTokenSource();
        var search = new GameBananaPackageProvider(123).SearchAsync("", take: 500, token: cancel.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.InRange(handler.Requests.Count, 1, 4);
    }

    [Fact]
    public async Task RateLimitStopsQueuedWorkAndIsNotReportedAsAnEmptySearch()
    {
        using var handler = new RecordingHandler { Status = HttpStatusCode.TooManyRequests }; using var clients = new ClientScope(handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new GameBananaPackageProvider(123).SearchAsync("", take: 500));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode); Assert.InRange(handler.Requests.Count, 1, 4);
    }

    private static int Query(Uri uri, string key) => int.Parse(uri.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).Single(pair => pair[0] == key)[1]);

    private sealed class ClientScope : IDisposable
    {
        private static readonly FieldInfo Field = typeof(SharedHttpClient).GetField("_uncachedAndCompressed", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object? _previous = Field.GetValue(null);
        private readonly HttpClient _client;
        public ClientScope(HttpMessageHandler handler) { _client = new HttpClient(handler); Field.SetValue(null, _client); }
        public void Dispose() { Field.SetValue(null, _previous); _client.Dispose(); }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public readonly ConcurrentBag<Uri> Requests = new();
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TimeSpan Delay = TimeSpan.FromMilliseconds(25);
        public HttpStatusCode Status = HttpStatusCode.OK;
        public int Peak; private int _active;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("gamebanana.com", request.RequestUri!.Host);
            Requests.Add(request.RequestUri);
            Started.TrySetResult();
            var active = Interlocked.Increment(ref _active);
            int old;
            do { old = Peak; if (old >= active) break; } while (Interlocked.CompareExchange(ref Peak, active, old) != old);
            try { await Task.Delay(Delay, token); return new HttpResponseMessage(Status) { Content = new StringContent("[]") }; }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
