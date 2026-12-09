using System.Net.Http;
using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class PackImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-pack-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly Uri Url = new("https://example.invalid/owned.r2pack");
    public PackImportTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    private LoaderConfig Config => new() { ModConfigDirectory = Path.Combine(_root, "Mods") };
    private Task<bool> Import(HttpClient client, Func<Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog.DownloadPackageViewModel, bool> show,
        Action<Stream> open, CancellationToken token = default) => PackImport.DownloadAndOpenAsync(Url, Config, client, show, open, TimeSpan.FromSeconds(5), token);

    [Fact]
    public async Task StreamsRawBytesAndReportsCompletion()
    {
        var bytes = Enumerable.Range(0, 300000).Select(i => (byte)i).ToArray();
        using var content = new TrackingContent(bytes);
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content })));
        var path = Path.Combine(_root, "raw.r2pack"); var progress = new List<double>();
        var package = new PackDownloadPackage(Url, path, client, TimeSpan.FromSeconds(5));
        Assert.Equal(path, await package.DownloadAsync("unused", new Sink(progress.Add)));
        Assert.Equal(bytes, File.ReadAllBytes(path)); Assert.Equal(bytes.Length, package.FileSize);
        Assert.Equal(1, progress.Last()); Assert.All(progress, value => Assert.InRange(value, 0, 1));
        Assert.True(content.Disposed);
    }

    [Fact]
    public async Task PreviewOwnsASeekableStreamAndTemporaryFileIsRemovedAfterward()
    {
        var bytes = Encoding.UTF8.GetBytes("owned raw pack bytes");
        using var client = Client(bytes);
        Stream? captured = null; string? path = null;
        Assert.True(await Import(client, _ => false, stream =>
        {
            captured = stream; path = ((FileStream)stream).Name;
            Assert.True(stream.CanRead && stream.CanSeek); Assert.True(File.Exists(path));
            using var output = new MemoryStream(); stream.CopyTo(output); Assert.Equal(bytes, output.ToArray());
        }));
        Assert.False(captured!.CanRead); Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        Assert.False(Directory.Exists(Config.GetModConfigDirectory()));
    }

    [Fact]
    public async Task ClosingProgressCancelsWithoutOpeningPreview()
    {
        using var slow = new BlockingStream();
        using var client = StreamClient(slow); var opened = false;
        Assert.False(await Import(client, model => { model.DownloadToken.Cancel(); return false; }, _ => opened = true));
        Assert.False(opened); Assert.True(slow.Disposed);
    }

    [Fact]
    public async Task ProgressDialogFailureCancelsAndObservesWorkerBeforeReturning()
    {
        using var slow = new BlockingStream(); using var client = StreamClient(slow);
        var expected = new InvalidOperationException("owned dialog failure");
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() => Import(client, _ => throw expected, _ => throw new Exception("preview"))));
        Assert.True(slow.Disposed);
    }

    [Fact]
    public async Task PreviewFailureStillClosesAndRemovesTheTemporaryFile()
    {
        using var client = Client(new byte[] { 1, 2, 3 });
        Stream? captured = null; string? path = null;
        await Assert.ThrowsAsync<InvalidDataException>(() => Import(client, _ => false, stream =>
        {
            captured = stream; path = ((FileStream)stream).Name; throw new InvalidDataException("owned preview failure");
        }));
        Assert.False(captured!.CanRead); Assert.False(File.Exists(path)); Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public async Task ExternalCancellationPropagates()
    {
        using var cancel = new CancellationTokenSource(); using var slow = new BlockingStream(); using var client = StreamClient(slow);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Import(client, _ => { cancel.Cancel(); return false; }, _ => throw new Exception("preview"), cancel.Token));
        Assert.True(slow.Disposed);
    }

    [Fact]
    public async Task PreCancellationStartsNoRequests()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); var calls = 0;
        using var client = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Import(client, _ => throw new Exception("dialog"), _ => throw new Exception("preview"), cancel.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task HttpFailureDoesNotCreateOutput()
    {
        using var content = new TrackingContent(new byte[] { 1 });
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = content })));
        var path = Path.Combine(_root, "missing.r2pack");
        await Assert.ThrowsAsync<HttpRequestException>(() => new PackDownloadPackage(Url, path, client, TimeSpan.FromSeconds(5)).DownloadAsync("unused", null));
        Assert.False(File.Exists(path)); Assert.True(content.Disposed);
    }

    [Fact]
    public async Task DeclaredLengthMismatchFailsInsteadOfOpeningAnIncompletePack()
    {
        using var content = new TrackingContent(new byte[] { 1, 2, 3 }); content.Headers.ContentLength = 100;
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content })));
        await Assert.ThrowsAsync<IOException>(() => Import(client, _ => false, _ => throw new Exception("preview")));
        Assert.True(content.Disposed);
    }

    [Fact]
    public async Task DownloadDeadlineCancelsABlockedBodyRead()
    {
        using var slow = new BlockingStream(); using var client = StreamClient(slow);
        var path = Path.Combine(_root, "timeout.r2pack");
        await Assert.ThrowsAsync<TimeoutException>(() => new PackDownloadPackage(Url, path, client, TimeSpan.FromMilliseconds(40)).DownloadAsync("unused", null));
        Assert.True(slow.Disposed);
    }

    [Fact]
    public async Task ExistingOutputIsPreserved()
    {
        var path = Path.Combine(_root, "existing.r2pack"); File.WriteAllText(path, "preserve");
        using var client = Client(new byte[] { 1, 2, 3 });
        await Assert.ThrowsAnyAsync<IOException>(() => new PackDownloadPackage(Url, path, client, TimeSpan.FromSeconds(5)).DownloadAsync("unused", null));
        Assert.Equal("preserve", File.ReadAllText(path));
    }

    private static HttpClient Client(byte[] bytes) => new(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) })));
    private static HttpClient StreamClient(Stream stream) => new(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) })));
    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
        public Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => _send = send;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => _send(request, token);
    }
    private sealed class Sink : IProgress<double>
    { private readonly Action<double> _report; public Sink(Action<double> report) => _report = report; public void Report(double value) => _report(value); }
    private sealed class TrackingContent : ByteArrayContent
    {
        public bool Disposed;
        public TrackingContent(byte[] bytes) : base(bytes) { }
        protected override void Dispose(bool disposing) { Disposed |= disposing; base.Dispose(disposing); }
    }
    private sealed class BlockingStream : Stream
    {
        public bool Disposed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        private static async Task<int> Block(CancellationToken token) { await Task.Delay(Timeout.Infinite, token); return 0; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => Block(token);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => new(Block(token));
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed |= disposing; base.Dispose(disposing); }
    }
}
