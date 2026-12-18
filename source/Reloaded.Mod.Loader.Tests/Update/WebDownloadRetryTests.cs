using System.Net.Http;
using Polly;
using Reloaded.Mod.Loader.Update.Providers.Web;

namespace Reloaded.Mod.Loader.Tests.Update;

public class WebDownloadRetryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-retry-tests-" + Guid.NewGuid().ToString("N"));
    private string Output => Path.Combine(_root, "archive.tmp");
    private readonly WebDownloadablePackage _package = new(new Uri("https://example.invalid/owned.zip"), false);
    public WebDownloadRetryTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    private static IAsyncPolicy FastRetry => Policy.Handle<HttpRequestException>().Or<IOException>().WaitAndRetryAsync(4, _ => TimeSpan.Zero);

    [Fact]
    public async Task ShorterSuccessfulRetryReplacesLongPartialAttemptAndClosesBothBodies()
    {
        using var partial = new Body(new byte[4096], failAfterBody: true);
        using var success = new Body(new byte[] { 7, 8, 9 }); var requests = 0;
        using var client = Client(_ => ++requests == 1 ? partial : success);
        await _package.DownloadArchiveAsync(client, Output, null, retryPolicy: FastRetry);
        Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(Output)); Assert.Equal(2, requests);
        Assert.True(partial.Disposed); Assert.True(success.Disposed);
        using var exclusive = File.Open(Output, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task FailedRetriesCloseEveryBodyAndLeaveOutputUnlocked()
    {
        var bodies = new List<Body>();
        using var client = Client(_ => { var stream = new Body(new byte[16], true); bodies.Add(stream); return stream; });
        await Assert.ThrowsAsync<IOException>(() => _package.DownloadArchiveAsync(client, Output, null, retryPolicy: FastRetry));
        Assert.Equal(5, bodies.Count); Assert.All(bodies, stream => Assert.True(stream.Disposed));
        using var exclusive = File.Open(Output, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task CancellationInterruptsRetryBackoffWithoutAnotherRequest()
    {
        var retrying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var policy = Policy.Handle<IOException>().WaitAndRetryAsync(4, _ => TimeSpan.FromSeconds(30), (_, _) => retrying.TrySetResult());
        using var cancel = new CancellationTokenSource(); using var partial = new Body(new byte[16], true); var requests = 0;
        using var client = Client(_ => { requests++; return partial; });
        var download = _package.DownloadArchiveAsync(client, Output, null, cancel.Token, policy);
        await retrying.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, requests); Assert.True(partial.Disposed);
    }

    [Fact]
    public async Task PreCancellationDoesNotCreateOutputOrSendRequest()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        using var client = Client(_ => throw new Exception("must not request"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _package.DownloadArchiveAsync(client, Output, null, cancel.Token));
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task SuccessfulEmptyRetryTruncatesPreviousAttemptToZero()
    {
        using var partial = new Body(new byte[4096], true); using var empty = new Body(Array.Empty<byte>()); var requests = 0;
        using var client = Client(_ => ++requests == 1 ? partial : empty);
        await _package.DownloadArchiveAsync(client, Output, null, retryPolicy: FastRetry);
        Assert.Empty(File.ReadAllBytes(Output)); Assert.True(partial.Disposed); Assert.True(empty.Disposed);
    }

    [Fact]
    public async Task ClientErrorIsNotRetriedByDefault()
    {
        var requests = 0;
        using var client = new HttpClient(new StatusHandler(() => { requests++; return HttpStatusCode.NotFound; }));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => _package.DownloadArchiveAsync(client, Output, null));
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode); Assert.Equal(1, requests);
    }

    private static HttpClient Client(Func<CancellationToken, Stream> body) => new(new Handler(body));
    private sealed class StatusHandler : HttpMessageHandler
    {
        private readonly Func<HttpStatusCode> _status;
        public StatusHandler(Func<HttpStatusCode> status) => _status = status;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(_status()) { Content = new ByteArrayContent(Array.Empty<byte>()) });
    }
    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<CancellationToken, Stream> _body;
        public Handler(Func<CancellationToken, Stream> body) => _body = body;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(_body(token)) });
    }
    private sealed class Body : Stream
    {
        private readonly MemoryStream _data; private readonly bool _failAfterBody;
        public bool Disposed;
        public Body(byte[] data, bool failAfterBody = false) { _data = new MemoryStream(data); _failAfterBody = failAfterBody; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _data.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        { var read = _data.Read(buffer, offset, count); if (read == 0 && _failAfterBody) throw new IOException("owned interrupted body"); return read; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(Read(buffer, offset, count)); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        { token.ThrowIfCancellationRequested(); var read = _data.Read(buffer.Span); if (read == 0 && _failAfterBody) throw new IOException("owned interrupted body"); return new ValueTask<int>(read); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; if (disposing) _data.Dispose(); base.Dispose(disposing); }
    }
}
