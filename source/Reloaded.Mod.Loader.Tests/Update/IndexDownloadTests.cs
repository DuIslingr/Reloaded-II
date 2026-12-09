using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Reloaded.Mod.Loader.Update.Index;
using Reloaded.Mod.Loader.Update.Utilities;
using Web = Reloaded.Mod.Loader.Update.Index.Utility.Web;

namespace Reloaded.Mod.Loader.Tests.Update;

public class IndexDownloadTests
{
    [Fact]
    public async Task ConcurrentIndexReadersShareBytesButHaveIndependentMutableModels()
    {
        using var handler = new Handler(); using var scope = new ClientScope(handler);
        var api = new IndexApi("https://index.test/" + Guid.NewGuid() + "/");
        var readers = Enumerable.Range(0, 8).Select(_ => api.GetIndexAsync()).ToArray();
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        handler.Release.SetResult();
        var indexes = await Task.WhenAll(readers);
        Assert.Equal(1, handler.Count);
        Assert.All(indexes, index => Assert.Equal(api.IndexUrl, index.BaseUrl));
        indexes[0].Sources.Clear();
        Assert.All(indexes.Skip(1), index => Assert.Single(index.Sources));
        Assert.Equal(1, handler.Disposals);
    }

    [Fact]
    public async Task FailedSharedDownloadCanBeRetried()
    {
        using var handler = new Handler { Fail = true }; using var scope = new ClientScope(handler);
        var uri = new Uri("https://index.test/" + Guid.NewGuid());
        var first = Web.DownloadAndDeserialize<Dictionary<string, object>>(uri);
        var second = Web.DownloadAndDeserialize<Dictionary<string, object>>(uri);
        handler.Release.SetResult();
        await Assert.ThrowsAsync<HttpRequestException>(() => first);
        await Assert.ThrowsAsync<HttpRequestException>(() => second);
        Assert.Equal(1, handler.Count);
        handler.Fail = false;
        Assert.NotNull(await Web.DownloadAndDeserialize<Dictionary<string, object>>(uri));
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task CompletedRemoteDownloadsAreNotPermanentlyMemoized()
    {
        using var handler = new Handler(); using var scope = new ClientScope(handler);
        handler.Release.SetResult();
        var uri = new Uri("https://index.test/" + Guid.NewGuid());
        await Web.DownloadAndDeserialize<Dictionary<string, object>>(uri);
        await Web.DownloadAndDeserialize<Dictionary<string, object>>(uri);
        Assert.Equal(2, handler.Count);
        Assert.Equal(2, handler.Disposals);
    }

    [Fact]
    public async Task DifferentUrisKeepIndependentDownloads()
    {
        using var handler = new Handler(); using var scope = new ClientScope(handler);
        var first = Web.DownloadAndDeserialize<object>(new Uri("https://index.test/" + Guid.NewGuid()));
        var second = Web.DownloadAndDeserialize<object>(new Uri("https://index.test/" + Guid.NewGuid()));
        Assert.Equal(2, handler.Count);
        handler.Release.SetResult();
        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task LocalIndexReadsCloseTheFileAndSeeEdits()
    {
        var path = Path.Combine(Path.GetTempPath(), "reloaded-index-" + Guid.NewGuid() + ".br");
        try
        {
            await File.WriteAllBytesAsync(path, Compress("{\"value\":1}"));
            Assert.Equal(1, (await Web.DownloadAndDeserialize<Dictionary<string, int>>(new Uri(path)))!["value"]);
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) file.Write(Compress("{\"value\":2}"));
            Assert.Equal(2, (await Web.DownloadAndDeserialize<Dictionary<string, int>>(new Uri(path)))!["value"]);
        }
        finally { File.Delete(path); }
    }

    private static byte[] Compress(string json)
    {
        using var output = new MemoryStream();
        using (var writer = new BrotliStream(output, CompressionLevel.Fastest, true)) writer.Write(Encoding.UTF8.GetBytes(json));
        return output.ToArray();
    }
    private sealed class ClientScope : IDisposable
    {
        private static readonly FieldInfo Field = typeof(SharedHttpClient).GetField("_cached", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object _previous = Field.GetValue(null);
        private readonly HttpClient _client;
        public ClientScope(HttpMessageHandler handler) { _client = new HttpClient(handler); Field.SetValue(null, _client); }
        public void Dispose() { Field.SetValue(null, _previous); _client.Dispose(); }
    }
    private sealed class Handler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count, Disposals;
        public bool Fail;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Count); Started.TrySetResult(); await Release.Task;
            if (Fail) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ObservedStream(Compress("{\"Sources\":{\"GB/1\":\"one.json.br\"}}"), () => Interlocked.Increment(ref Disposals))) };
        }
    }
    private sealed class ObservedStream : MemoryStream
    {
        private readonly Action _closed;
        private bool _disposed;
        public ObservedStream(byte[] bytes, Action closed) : base(bytes) => _closed = closed;
        protected override void Dispose(bool disposing) { if (!_disposed) { _disposed = true; _closed(); } base.Dispose(disposing); }
    }
}
