using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Moq;
using NuGet.Protocol.Core.Types;
using Reloaded.Mod.Loader.Update.Index;
using Reloaded.Mod.Loader.Update.Index.Provider;
using Reloaded.Mod.Loader.Update.Utilities;
using Reloaded.Mod.Loader.Update.Utilities.Nuget.Interfaces;

namespace Reloaded.Mod.Loader.Tests.Update;

public class NuGetIndexReadinessTests
{
    [Fact]
    public async Task InitialSearchWaitsForPreferredIndexInsteadOfStartingFallback()
    {
        using var fixture = new Fixture();
        var provider = new IndexedNuGetPackageProvider(fixture.Repository.Object);
        var search = provider.SearchAsync("");
        await fixture.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(search.IsCompleted);
        fixture.VerifySearches(0);
        fixture.Handler.Release.SetResult();
        Assert.Empty(await search.WaitAsync(TimeSpan.FromSeconds(3)));
        fixture.VerifySearches(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrUnsupportedIndexStillUsesFallback(bool fail)
    {
        using var fixture = new Fixture(); fixture.Handler.Fail = fail; fixture.Handler.Supported = false;
        var provider = new IndexedNuGetPackageProvider(fixture.Repository.Object);
        var search = provider.SearchAsync("test", 3, 17);
        fixture.Handler.Release.SetResult();
        Assert.Empty(await search.WaitAsync(TimeSpan.FromSeconds(3)));
        fixture.Repository.Verify(r => r.Search("test", false, 3, 17, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CancelledWaitReturnsPromptlyWithoutCancellingInitializationForLaterSearches()
    {
        using var fixture = new Fixture();
        var provider = new IndexedNuGetPackageProvider(fixture.Repository.Object);
        using var cancel = new CancellationTokenSource();
        var first = provider.SearchAsync("", token: cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(2)));
        fixture.VerifySearches(0);
        fixture.Handler.Release.SetResult();
        Assert.Empty(await provider.SearchAsync("").WaitAsync(TimeSpan.FromSeconds(3)));
        fixture.VerifySearches(0);
    }

    [Fact]
    public async Task AlreadyCancelledSearchDoesNotStartFallback()
    {
        using var fixture = new Fixture();
        var provider = new IndexedNuGetPackageProvider(fixture.Repository.Object);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.SearchAsync("", token: cancel.Token));
        fixture.VerifySearches(0);
        fixture.Handler.Release.SetResult();
        await provider.SearchAsync(""); // Drain initialization before restoring the shared fake client.
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly FieldInfo Field = typeof(SharedHttpClient).GetField("_cached", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object _previous = Field.GetValue(null);
        private readonly HttpClient _client;
        public readonly Mock<INugetRepository> Repository = new();
        public readonly Handler Handler = new();
        public Fixture()
        {
            var source = "https://nuget.test/" + Guid.NewGuid();
            Repository.SetupGet(r => r.SourceUrl).Returns(source);
            Repository.SetupGet(r => r.FriendlyName).Returns("Owned offline fixture");
            Repository.Setup(r => r.Search(It.IsAny<string>(), false, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<IPackageSearchMetadata>());
            Handler.Source = source;
            _client = new HttpClient(Handler); Field.SetValue(null, _client);
        }
        public void VerifySearches(int count) => Repository.Verify(r => r.Search(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Exactly(count));
        public void Dispose() { Handler.Release.TrySetResult(); Field.SetValue(null, _previous); _client.Dispose(); }
    }
    private sealed class Handler : HttpMessageHandler
    {
        public string Source;
        public bool Fail, Supported = true;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Started.TrySetResult(); await Release.Task;
            if (Fail) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var json = request.RequestUri.AbsolutePath.EndsWith("/Index.json.br")
                ? JsonSerializer.Serialize(new { Sources = Supported ? new Dictionary<string, string> { [Routes.Source.GetNuGetIndexKey(Source)] = "packages.br" } : new Dictionary<string, string>() })
                : "{\"Packages\":[]}";
            using var output = new MemoryStream();
            using (var writer = new BrotliStream(output, CompressionLevel.Fastest, true)) writer.Write(Encoding.UTF8.GetBytes(json));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(output.ToArray()) };
        }
    }
}
