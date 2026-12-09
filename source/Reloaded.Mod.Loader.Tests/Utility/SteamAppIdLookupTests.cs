using System.Diagnostics;
using Indieteur.SAMAPI;
using Reloaded.Mod.Loader.Utilities.Steam;
using Xunit.Abstractions;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class SteamAppIdLookupTests
{
    private readonly ITestOutputHelper _output;
    public SteamAppIdLookupTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void NestedGameUsesOnlyItsValidatedManifestAndCachesSuccessfulIdentity()
    {
        using var fixture = new Fixture(); var scans = 0;
        var lookup = new SteamAppIdLookup(fixture.Game, "2161700", () => { scans++; return fixture.All(); });
        Assert.Equal(2161700, lookup.Find());
        File.Delete(fixture.Manifest);
        Assert.Equal(2161700, lookup.Find()); Assert.Equal(0, scans);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("0")] [InlineData("bad")] [InlineData("21617000000000000")]
    public void MissingOrNonSteamHintUsesExistingScan(string hint)
    {
        using var fixture = new Fixture(); var scans = 0;
        Assert.Equal(2161700, new SteamAppIdLookup(fixture.Game, hint, () => { scans++; return fixture.All(); }).Find());
        Assert.Equal(1, scans);
    }

    [Theory]
    [InlineData("42", "Game")] [InlineData("2161700", "GameSibling")]
    public void HintCannotOverrideManifestIdentityOrLocation(string manifestId, string installDir)
    {
        using var fixture = new Fixture();
        fixture.Write(fixture.Manifest, manifestId, installDir);
        var scans = 0;
        var result = new SteamAppIdLookup(fixture.Game, "2161700", () => { scans++; return Array.Empty<SteamApp>(); }).Find();
        Assert.Null(result); Assert.Equal(1, scans);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void BrokenOrOversizedManifestFallsBackWithoutLeavingItOpen(bool oversized)
    {
        using var fixture = new Fixture();
        var app = fixture.All().Single();
        File.WriteAllText(fixture.Manifest, oversized ? new string('x', 1024 * 1024 + 1) : "broken {");
        Assert.Equal(2161700, new SteamAppIdLookup(fixture.Game, "2161700", () => new[] { app }).Find());
        using var exclusive = new FileStream(fixture.Manifest, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void FallbackDoesNotMistakeASiblingPrefixForTheGame()
    {
        using var fixture = new Fixture();
        var sibling = Path.Combine(fixture.Root, "steamapps", "common", "GameSibling", "bin"); Directory.CreateDirectory(sibling);
        Assert.Null(new SteamAppIdLookup(sibling, null, fixture.All).Find());
    }

    [Fact]
    public void FailedLookupCanRecoverWhenSteamBecomesAvailable()
    {
        using var fixture = new Fixture(); var scans = 0;
        var lookup = new SteamAppIdLookup(fixture.Game, null, () => ++scans == 1 ? Array.Empty<SteamApp>() : fixture.All());
        Assert.Null(lookup.Find()); Assert.Equal(2161700, lookup.Find()); Assert.Equal(2, scans);
    }

    [Theory]
    [InlineData(50)] [InlineData(200)] [InlineData(500)]
    public void NearbyManifestAvoidsUnrelatedManifestParsing(int unrelated)
    {
        using var fixture = new Fixture();
        for (var i = 0; i < unrelated; i++) fixture.Write(Path.Combine(fixture.Root, "steamapps", $"appmanifest_{1000000 + i}.acf"), (1000000 + i).ToString(), "Unrelated" + i);
        foreach (var hint in new[] { (string)null, "2161700" })
        {
            var rows = new List<object>();
            for (var i = 0; i < 5; i++)
            {
                var scanned = 0;
                var before = GC.GetTotalAllocatedBytes(true); var watch = Stopwatch.StartNew();
                var id = new SteamAppIdLookup(fixture.Game, hint, () => { scanned++; return fixture.All(); }).Find();
                watch.Stop(); var allocated = GC.GetTotalAllocatedBytes(true) - before;
                Assert.Equal(2161700, id); Assert.Equal(hint == null ? 1 : 0, scanned);
                rows.Add(new { elapsedMs = watch.Elapsed.TotalMilliseconds, allocatedBytes = allocated, manifestsParsed = scanned == 0 ? 1 : unrelated + 1 });
            }
            _output.WriteLine("RELOADED_STEAM_LOOKUP " + JsonSerializer.Serialize(new { unrelated, nearby = hint != null, rows }));
        }
    }

    private sealed class Fixture : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "reloaded-steam-" + Guid.NewGuid());
        public string Game => Path.Combine(Root, "steamapps", "common", "Game", "P3R", "Binaries", "Win64");
        public string Manifest => Path.Combine(Root, "steamapps", "appmanifest_2161700.acf");
        public Fixture() { Directory.CreateDirectory(Game); Write(Manifest, "2161700", "Game"); }
        public void Write(string path, string id, string name) => File.WriteAllText(path, $"\"AppState\"\n{{\n\"appid\" \"{id}\"\n\"name\" \"Owned fixture\"\n\"installdir\" \"{name}\"\n}}\n");
        public SteamApp[] All() => Directory.GetFiles(Path.Combine(Root, "steamapps"), "appmanifest_*.acf").Select(path => new SteamApp(path, Root)).ToArray();
        public void Dispose() => Directory.Delete(Root, true);
    }
}
