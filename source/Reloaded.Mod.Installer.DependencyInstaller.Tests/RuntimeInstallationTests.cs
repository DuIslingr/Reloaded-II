using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Reloaded.Mod.Installer.DependencyInstaller.Tests;

public sealed class RuntimeInstallationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-installer-tests-" + Guid.NewGuid().ToString("N"));
    public RuntimeInstallationTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, ".reloaded-installer-owned"), "owned");
    }
    public void Dispose() => Directory.Delete(_root, true);
    private static MissingDependency Dep(int i = 0) => new() { FriendlyName = "fixture-" + i, Url = "https://example.invalid/runtime", Parameters = new[] { "/quiet" } };
    private Task Run(IEnumerable<MissingDependency> items,
        Func<MissingDependency, string, IProgress<double>, CancellationToken, Task>? download = null,
        Func<string, IEnumerable<string>, CancellationToken, Task<int>>? install = null,
        IProgress<double>? progress = null, Action<string>? describe = null, CancellationToken token = default) =>
        DependencyInstaller.DownloadAndInstallRuntimesCoreAsync(items, _root, progress!, describe!, token,
            download ?? ((_, path, _, _) => File.WriteAllTextAsync(path, "complete")),
            install ?? ((_, _, _) => Task.FromResult(0)));

    [Fact]
    public async Task PublicEmptyWorkloadAcceptsNullCallbacks()
    {
        await DependencyInstaller.DownloadAndInstallRuntimesAsync(Array.Empty<MissingDependency>(), _root, null!, null!);
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task EmptyWorkloadReportsCompletionWithoutStartingOperations()
    {
        var reports = new List<double>();
        await Run(Array.Empty<MissingDependency>(), (_, _, _, _) => throw new Exception("download"),
            (_, _, _) => throw new Exception("install"), new Sink(reports.Add), _ => throw new Exception("status"));
        Assert.Equal(new[] { 1.0 }, reports);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1641)]
    [InlineData(3010)]
    public async Task AcceptedInstallerExitCodesComplete(int code)
    {
        var sentinel = Path.Combine(_root, "caller-file"); File.WriteAllText(sentinel, "preserve");
        await Run(new[] { Dep() }, install: (path, arguments, _) =>
        {
            Assert.Equal("complete", File.ReadAllText(path));
            Assert.Equal(new[] { "/quiet" }, arguments);
            return Task.FromResult(code);
        });
        Assert.Empty(Directory.GetDirectories(_root));
        Assert.Equal("preserve", File.ReadAllText(sentinel));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1603)]
    [InlineData(-1)]
    public async Task FailedInstallerDoesNotReportSuccess(int code)
    {
        var reports = new ConcurrentQueue<double>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(new[] { Dep() },
            install: (_, _, _) => Task.FromResult(code), progress: new Sink(reports.Enqueue)));
        Assert.Contains(code.ToString(), error.Message);
        Assert.DoesNotContain(1.0, reports);
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task ProducerFailureWaitsForActiveInstallerBeforeCleaningUp()
    {
        var started = Signal(); var release = Signal(); var failed = Signal();
        var task = Run(new[] { Dep(0), Dep(1) }, async (dep, path, _, token) =>
        {
            if (dep.FriendlyName == "fixture-1")
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); failed.SetResult();
                throw new IOException("controlled download failure");
            }
            await File.WriteAllTextAsync(path, "complete", token);
        }, async (_, _, _) => { started.SetResult(); await release.Task; return 0; });
        try
        {
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(task.IsCompleted);
            Assert.Single(Directory.GetDirectories(_root));
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<IOException>(() => task);
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task ConsumerFailureWaitsForProducerToStopWriting()
    {
        var secondDownload = Signal(); var release = Signal(); var installFailed = Signal();
        var task = Run(new[] { Dep(0), Dep(1) }, async (dep, path, _, _) =>
        {
            if (dep.FriendlyName == "fixture-1") { secondDownload.SetResult(); await release.Task; }
            await File.WriteAllTextAsync(path, "complete");
        }, async (_, _, _) => { await secondDownload.Task; installFailed.SetResult(); return 1603; });
        try
        {
            await installFailed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(task.IsCompleted);
            Assert.Single(Directory.GetDirectories(_root));
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task CancellationDuringDownloadStopsAndCleansPartialFile()
    {
        using var cancel = new CancellationTokenSource(); var started = Signal(); var installs = 0;
        var task = Run(new[] { Dep() }, async (_, path, _, token) =>
        {
            await File.WriteAllTextAsync(path, "partial", token); started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, (_, _, _) => { installs++; return Task.FromResult(0); }, token: cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, installs); Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task CancellationDrainsCurrentInstallerAndStartsNoNextInstaller()
    {
        using var cancel = new CancellationTokenSource(); var started = Signal(); var release = Signal(); var installs = 0;
        var task = Run(new[] { Dep(0), Dep(1) }, install: async (_, _, _) =>
        { Interlocked.Increment(ref installs); started.TrySetResult(); await release.Task; return 0; }, token: cancel.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
            Assert.False(task.IsCompleted); Assert.Single(Directory.GetDirectories(_root));
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(1, installs); Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task PreCancellationStartsNoWork()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new[] { Dep() },
            (_, _, _, _) => throw new Exception("download"), token: cancel.Token));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task PreCancelledDependencyCheckDoesNotEnumerateOrResolveRuntimes()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DependencyInstaller.CheckAndInstallMissingRuntimesAsync(
            Path.Combine(_root, "not-a-folder"), _root, null!, _ => throw new Exception("status callback"), cancel.Token));
    }

    [Fact]
    public async Task ProgressIsMonotonicAndFinishesOnlyAfterAllInstalls()
    {
        var values = new ConcurrentQueue<double>(); var installed = 0;
        await Run(Enumerable.Range(0, 5).Select(Dep), (_, path, progress, _) =>
        {
            progress.Report(0); progress.Report(0.5); File.WriteAllText(path, "complete"); progress.Report(1);
            return Task.CompletedTask;
        }, (_, _, _) => { Interlocked.Increment(ref installed); return Task.FromResult(0); }, new Sink(value =>
        {
            Assert.InRange(value, 0, 1); if (value == 1) Assert.Equal(5, Volatile.Read(ref installed)); values.Enqueue(value);
        }));
        Assert.Equal(values.Order(), values); Assert.Equal(1, values.Last());
    }

    [Fact]
    public async Task CallbackFailureIsObservedAndOwnedDirectoryRemoved()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(new[] { Dep() },
            describe: _ => throw new InvalidOperationException("callback failure")));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task HttpFailureIsNotQueuedForInstallation(HttpStatusCode code)
    {
        using var client = Client(_ => new HttpResponseMessage(code)); var installed = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => Run(new[] { Dep() },
            (dep, path, report, token) => DependencyInstaller.DownloadRuntimeAsync(dep, path, report, token, client),
            (_, _, _) => { installed++; return Task.FromResult(0); }));
        Assert.Equal(0, installed); Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task TruncatedBodyIsRejectedBeforeInstallation()
    {
        using var client = Client(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[10]) };
            response.Content.Headers.ContentLength = 20; return response;
        });
        await Assert.ThrowsAsync<IOException>(() => Run(new[] { Dep() },
            (dep, path, report, token) => DependencyInstaller.DownloadRuntimeAsync(dep, path, report, token, client),
            (_, _, _) => throw new Exception("must not install")));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task UnknownContentLengthNeverReportsInvalidProgress()
    {
        using var client = Client(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StreamContent(new Unseekable(new byte[1000])) });
        await Run(new[] { Dep() }, (dep, path, report, token) =>
            DependencyInstaller.DownloadRuntimeAsync(dep, path, report, token, client), progress: new Sink(v => Assert.InRange(v, 0, 1)));
    }

    [Fact]
    public async Task BodyReadUsesTimeoutAndCancellationToken()
    {
        using var client = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BlockingRead()) });
        client.Timeout = TimeSpan.FromMilliseconds(50);
        await Assert.ThrowsAsync<TimeoutException>(() => Run(new[] { Dep() },
            (dep, path, report, token) => DependencyInstaller.DownloadRuntimeAsync(dep, path, report, token, client)));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task PublicFileUriPathInstallsThroughControlledCoreAdapter()
    {
        var file = Path.Combine(_root, "source.bin"); await File.WriteAllTextAsync(file, "fixture bytes");
        using var client = new HttpClient(); var dep = Dep(); dep.Url = new Uri(file).AbsoluteUri;
        await Run(new[] { dep }, (item, path, report, token) =>
            DependencyInstaller.DownloadRuntimeAsync(item, path, report, token, client), (path, _, _) =>
        { Assert.Equal("fixture bytes", File.ReadAllText(path)); return Task.FromResult(0); });
        Assert.Equal("fixture bytes", File.ReadAllText(file));
    }

    [Fact]
    public async Task LoopbackHttpDownloadCompletesBeforeInstallerReadsIt()
    {
        var bytes = Enumerable.Range(0, 180000).Select(i => (byte)i).ToArray();
        using var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serve = Task.Run(async () =>
        {
            using var peer = await server.AcceptTcpClientAsync(deadline.Token);
            using var stream = peer.GetStream(); await ReadHeaders(stream, deadline.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), deadline.Token);
            await stream.WriteAsync(bytes, deadline.Token);
        });
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        var dep = Dep(); dep.Url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/runtime";
        await Run(new[] { dep }, (item, path, progress, token) =>
            DependencyInstaller.DownloadRuntimeAsync(item, path, progress, token, client), (path, _, _) =>
            { Assert.Equal(bytes, File.ReadAllBytes(path)); return Task.FromResult(0); }, token: deadline.Token);
        await serve;
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public async Task CancellingRealHttpBodyReadDoesNotInstallPartialDownload()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sent = Signal(); var release = Signal(); var installed = false;
        var serve = Task.Run(async () =>
        {
            using var peer = await server.AcceptTcpClientAsync(cancel.Token);
            using var stream = peer.GetStream(); await ReadHeaders(stream, cancel.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100000\r\nConnection: close\r\n\r\npartial"), cancel.Token);
            sent.SetResult(); await release.Task;
        });
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        var dep = Dep(); dep.Url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/runtime";
        var task = Run(new[] { dep }, (item, path, progress, token) =>
            DependencyInstaller.DownloadRuntimeAsync(item, path, progress, token, client), (_, _, _) =>
            { installed = true; return Task.FromResult(0); }, token: cancel.Token);
        try
        {
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        }
        finally { release.TrySetResult(); await serve; }
        Assert.False(installed); Assert.Empty(Directory.GetDirectories(_root));
    }

    [WorkerTheory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task ProcessAdapterWaitsForOwnedChildAndReadsExitCode(int code)
    {
        var result = await DependencyInstaller.ExecuteAsAdminAsync(Path.Combine(_root, "placeholder.exe"),
            Array.Empty<string>(), CancellationToken.None, info => StartWorker(info, code, false));
        Assert.Equal(code, result); Assert.True(File.Exists(Path.Combine(_root, "worker-finished")));
    }

    [WorkerFact]
    public async Task CancellingStartedProcessDoesNotAbandonIt()
    {
        using var cancel = new CancellationTokenSource();
        var task = DependencyInstaller.ExecuteAsAdminAsync(Path.Combine(_root, "placeholder.exe"), Array.Empty<string>(),
            cancel.Token, info => StartWorker(info, 0, true));
        var deadline = Stopwatch.StartNew();
        try
        {
            while (!File.Exists(Path.Combine(_root, "worker-started")))
            { Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(5)); await Task.Delay(10); }
            cancel.Cancel(); Assert.False(task.IsCompleted);
        }
        finally { File.WriteAllText(Path.Combine(_root, "worker-release"), "release"); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(File.Exists(Path.Combine(_root, "worker-finished")));
    }

    [Fact]
    public async Task ProcessStartFailureIsNotSuccess()
    {
        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => DependencyInstaller.ExecuteAsAdminAsync(
            Path.Combine(_root, "missing.exe"), Array.Empty<string>(), CancellationToken.None,
            _ => throw new System.ComponentModel.Win32Exception(1223)));
    }

    private Process StartWorker(ProcessStartInfo info, int exitCode, bool wait)
    {
        Assert.True(info.UseShellExecute); Assert.Equal("runas", info.Verb);
        var worker = Environment.GetEnvironmentVariable("RELOADED_INSTALLER_FIXTURE") ?? throw new Exception("Owned worker fixture path required.");
        Assert.True(File.Exists(worker));
        info.UseShellExecute = false; info.Verb = "";
        info.FileName = Environment.GetEnvironmentVariable("RELOADED_INSTALLER_DOTNET") ?? throw new Exception("Private/test dotnet host required.");
        info.Arguments = $"\"{worker}\" {exitCode} \"{_root}\" {(wait ? "wait" : "exit")}";
        return Process.Start(info)!;
    }
    // These tests run a separate worker program through a test dotnet host, which tools/performance/
    // run-windows-runtime-install.ps1 provides. Without them, skip rather than fail.
    private const string WorkerSkipReason = "Set RELOADED_INSTALLER_FIXTURE and RELOADED_INSTALLER_DOTNET (see tools/performance/run-windows-runtime-install.ps1).";
    private static bool HasWorker => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RELOADED_INSTALLER_FIXTURE"))
                                     && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RELOADED_INSTALLER_DOTNET"));
    private sealed class WorkerFactAttribute : FactAttribute
    { public WorkerFactAttribute() { if (!HasWorker) Skip = WorkerSkipReason; } }
    private sealed class WorkerTheoryAttribute : TheoryAttribute
    { public WorkerTheoryAttribute() { if (!HasWorker) Skip = WorkerSkipReason; } }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task ReadHeaders(NetworkStream stream, CancellationToken token)
    {
        var header = new StringBuilder(); var value = new byte[1];
        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (header.Length > 8192 || await stream.ReadAsync(value, token) == 0) throw new IOException("Invalid test HTTP request.");
            header.Append((char)value[0]);
        }
    }
    private sealed class Sink(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }
    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> response) => new(new Handler(response));
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(response(request)); }
    private class Unseekable(byte[] data) : MemoryStream(data)
    { public override bool CanSeek => false; }
    private sealed class BlockingRead : Unseekable
    {
        public BlockingRead() : base(Array.Empty<byte>()) { }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        { await Task.Delay(Timeout.Infinite, token); return 0; }
    }
}
