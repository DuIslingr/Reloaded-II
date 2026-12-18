using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Moq;
using NuGet.Packaging.Core;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using Reloaded.Mod.Loader.Update.Providers.NuGet;
using Reloaded.Mod.Loader.Update.Providers.Web;
using Reloaded.Mod.Loader.Update.Utilities.Nuget.Interfaces;
using Reloaded.Mod.Loader.Update.Utilities;
using Xunit.Abstractions;

namespace Reloaded.Mod.Loader.Tests.Update;

public class NuGetFallbackTests
{
    private readonly ITestOutputHelper _output;
    public NuGetFallbackTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataIsBoundedAcrossConcurrentProvidersAndStillPopulates(bool background)
    {
        await using var fixture = new Fixture();
        var providers = Enumerable.Range(0, 3).Select(_ => new NuGetPackageProvider(fixture.Repository.Object, getExtraDataAsync: background)).ToArray();
        var packages = (await Task.WhenAll(providers.Select(p => p.SearchAsync("", take: 12)))).SelectMany(p => p).ToArray();
        await WaitUntil(() => packages.All(p => p.Published != null && p.FileSize == 1024 && p.Changelog == "Owned notes" && p.MarkdownReadme == "Owned readme"));
        _output.WriteLine("RELOADED_NUGET_FALLBACK " + JsonSerializer.Serialize(new { background, packages = packages.Length, peakOperations = fixture.Peak, started = fixture.Started, wireRequests = fixture.Requests.Count }));
        Assert.Equal(36, packages.Length);
        Assert.InRange(fixture.Peak, 1, 4);
        Assert.All(packages, p => Assert.Equal("1.0.0", p.Version.ToString()));
    }

    [Fact]
    public async Task CancellationStopsInFlightAndQueuedMetadata()
    {
        await using var fixture = new Fixture { BlockMetadata = true };
        using var cancel = new CancellationTokenSource();
        var provider = new NuGetPackageProvider(fixture.Repository.Object, getExtraDataAsync: false);
        var search = provider.SearchAsync("", take: 12, token: cancel.Token);
        await fixture.MetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(3)));
        await WaitUntil(() => fixture.Active == 0);
        var startedAfterCancellation = fixture.Started;
        await Task.Delay(150);
        Assert.Equal(startedAfterCancellation, fixture.Started);
        Assert.InRange(fixture.Peak, 1, 4);
    }

    [Fact]
    public async Task CancellationAlsoStopsMetadataAfterResultsHaveBeenReturned()
    {
        await using var fixture = new Fixture { BlockMetadata = true };
        fixture.Repository.Setup(r => r.Search(It.IsAny<string>(), false, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(fixture.Packages.Take(1));
        using var cancel = new CancellationTokenSource();
        Assert.Single(await new NuGetPackageProvider(fixture.Repository.Object).SearchAsync("", token: cancel.Token));
        await fixture.MetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancel.Cancel();
        await WaitUntil(() => fixture.Active == 0);
        var started = fixture.Started;
        await Task.Delay(150);
        Assert.Equal(started, fixture.Started);
    }

    [Fact]
    public async Task CancellationIsPreservedWhenRepositoryReturnsAnEmptyResult()
    {
        await using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        fixture.Repository.Setup(r => r.Search(It.IsAny<string>(), false, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cancel.Cancel(); return Task.FromResult(Enumerable.Empty<IPackageSearchMetadata>()); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NuGetPackageProvider(fixture.Repository.Object).SearchAsync("", token: cancel.Token));
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task AlreadyCancelledSearchDoesNotQueryRepository()
    {
        await using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NuGetPackageProvider(fixture.Repository.Object).SearchAsync("", token: cancel.Token));
        fixture.Repository.Verify(r => r.Search(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task AppFilteredPagingUsesTheSearchCancellationToken()
    {
        await using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        fixture.Repository.Setup(r => r.Search("game.exe", false, 0, 1000, It.IsAny<CancellationToken>()))
            .Returns(async (string text, bool pre, int skip, int take, CancellationToken token) =>
            {
                Assert.Equal(cancel.Token, token);
                cancel.Cancel(); await Task.Delay(1, token); return Array.Empty<IPackageSearchMetadata>();
            });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NuGetPackageProvider(fixture.Repository.Object, "game.exe").SearchAsync("", token: cancel.Token));
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task ExistingPublicFiveArgumentHelperStillWorks()
    {
        await using var fixture = new Fixture();
        var package = await WebDownloadablePackage.FromNuGetAsync(fixture.Packages[0], fixture.Repository.Object, false, true, false);
        Assert.Equal("Owned notes", package.Changelog);
        Assert.Equal(1024, package.FileSize);
    }

    private static async Task WaitUntil(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }

    // Complete loopback-only NuGet fixture. The shipping resolver and metadata code
    // execute normally; no real NuGet or GameBanana endpoint is contacted.
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentBag<Task> _connections = new();
        private readonly Task _accept;
        private readonly string _base;
        private static readonly FieldInfo CachedClient = typeof(SharedHttpClient).GetField("_cachedAndCompressed", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object _previousClient = CachedClient.GetValue(null);
        private readonly HttpClient _client = new();
        private int _active, _peak, _started;
        public bool BlockMetadata;
        public int Active => Volatile.Read(ref _active);
        public int Peak => Volatile.Read(ref _peak);
        public int Started => Volatile.Read(ref _started);
        public readonly ConcurrentBag<string> Requests = new();
        public readonly TaskCompletionSource MetadataStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Mock<INugetRepository> Repository = new();
        public readonly IPackageSearchMetadata[] Packages;

        public Fixture()
        {
            _listener.Start(); _base = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/";
            CachedClient.SetValue(null, _client);
            Packages = Enumerable.Range(0, 12).Select(i =>
            {
                var mock = new Mock<IPackageSearchMetadata>();
                mock.SetupGet(p => p.Identity).Returns(new PackageIdentity("owned" + i, NuGetVersion.Parse("1.0.0")));
                mock.SetupGet(p => p.Tags).Returns("game.exe");
                mock.SetupGet(p => p.ReadmeUrl).Returns(new Uri(_base + "readme/owned" + i + ".md"));
                mock.SetupGet(p => p.Published).Returns(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
                return mock.Object;
            }).ToArray();
            Repository.SetupGet(r => r.SourceUrl).Returns(_base + "v3/index.json");
            Repository.SetupGet(r => r.FriendlyName).Returns("Owned loopback NuGet fixture");
            Repository.Setup(r => r.Search(It.IsAny<string>(), false, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(Packages);
            Repository.Setup(r => r.GetPackageDetails(It.IsAny<PackageIdentity>(), It.IsAny<CancellationToken>()))
                .Returns(async (PackageIdentity id, CancellationToken token) => await Metadata(async () =>
                { await Delay(token); return Packages.Single(p => p.Identity.Equals(id)); }));
            Repository.Setup(r => r.DownloadNuspecAsync(It.IsAny<PackageIdentity>(), It.IsAny<CancellationToken>()))
                .Returns(async (PackageIdentity id, CancellationToken token) => await Metadata(async () =>
                { await Delay(token); return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><package><metadata><id>{id.Id}</id><version>1.0.0</version><authors>Owned fixture</authors><description>Test</description><releaseNotes>Owned notes</releaseNotes></metadata></package>"); }));
            _accept = Accept();
        }
        private async Task Delay(CancellationToken token)
        {
            MetadataStarted.TrySetResult();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
            await Task.Delay(BlockMetadata ? Timeout.Infinite : 35, cancel.Token);
        }
        private async Task<T> Metadata<T>(Func<Task<T>> operation)
        {
            var active = Interlocked.Increment(ref _active); Interlocked.Increment(ref _started);
            int old;
            do { old = _peak; if (old >= active) break; } while (Interlocked.CompareExchange(ref _peak, active, old) != old);
            try { return await operation(); }
            finally { Interlocked.Decrement(ref _active); }
        }
        private async Task Accept()
        {
            try
            {
                while (!_stop.IsCancellationRequested) _connections.Add(Serve(await _listener.AcceptTcpClientAsync(_stop.Token)));
            }
            catch (OperationCanceledException) { }
        }
        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, true);
                    // A client that disconnects without a request (e.g. while the test is disposing) gives null.
                    var requestLine = await reader.ReadLineAsync(_stop.Token);
                    var request = requestLine?.Split(' ');
                    if (request == null || request.Length < 2)
                        return;

                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token))) { }
                    var path = new Uri(new Uri(_base), request[1]).AbsolutePath; Requests.Add(path);
                    await Metadata(async () =>
                    {
                        await Task.Delay(35, _stop.Token);
                        var id = path.Split('/').ElementAtOrDefault(2) ?? "owned0";
                        var content = _base + "flat/" + id + "/1.0.0/" + id + ".1.0.0.nupkg";
                        object leaf = new { catalogEntry = new { id, version = "1.0.0", listed = true, description = "Owned fixture", authors = "Fixture", published = "2026-01-01T00:00:00Z", packageContent = content }, packageContent = content };
                        var json = path == "/v3/index.json"
                            ? JsonSerializer.Serialize(new { version = "3.0.0", resources = new object[] {
                                new Dictionary<string, string> { ["@id"] = _base + "registration/", ["@type"] = "RegistrationsBaseUrl/3.6.0" },
                                new Dictionary<string, string> { ["@id"] = _base + "flat/", ["@type"] = "PackageBaseAddress/3.0.0" } } })
                            : path.EndsWith("/index.json") && path.StartsWith("/flat/") ? "{\"versions\":[\"1.0.0\"]}"
                            : path.EndsWith("/index.json") ? JsonSerializer.Serialize(new { count = 1, items = new[] { new { count = 1, lower = "1.0.0", upper = "1.0.0", items = new[] { leaf } } } })
                            : JsonSerializer.Serialize(leaf);
                        var bytes = path.EndsWith(".nupkg") ? new byte[1024] : Encoding.UTF8.GetBytes(path.StartsWith("/readme/") ? "Owned readme" : json);
                        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(header, _stop.Token);
                        if (request[0] != "HEAD") await stream.WriteAsync(bytes, _stop.Token);
                        return true;
                    });
                }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
            }
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel(); _listener.Stop();
            await _accept;
            await Task.WhenAll(_connections.ToArray());
            CachedClient.SetValue(null, _previousClient); _client.Dispose();
            _stop.Dispose();
        }
    }
}
