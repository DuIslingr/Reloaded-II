using System.Reflection;
using System.Net.Http;
using Reloaded.Mod.Loader.Update.Caching;
using Reloaded.Mod.Loader.Update.Index.Provider;
using Reloaded.Mod.Loader.Update.Packs;
using Reloaded.Mod.Loader.Update.Providers.Web;
using Package = Reloaded.Mod.Loader.Update.Index.Structures.Package;
using PackageList = Reloaded.Mod.Loader.Update.Index.Structures.PackageList;
using IndexRoutes = Reloaded.Mod.Loader.Update.Index.Routes;
using UpdateIndex = Reloaded.Mod.Loader.Update.Index.Structures.Index;
using CommunityIndex = Reloaded.Mod.Loader.Community.Config.Index;

namespace Reloaded.Mod.Loader.Tests.Update;

/// <summary>
/// Tests for package search, index and update fixes.
/// </summary>
public class UpdateSearchReviewFixTests
{
    private const string AppId = "game.exe";

    [Fact]
    public void SplitNuGetTags_AcceptsAllNuGetSeparators()
    {
        Assert.Equal(new[] { "a", "b", "c", "d" }, WebDownloadablePackage.SplitNuGetTags("a, b;c d"));
        Assert.Null(WebDownloadablePackage.SplitNuGetTags(null));
    }

    [Fact]
    public async Task NuGetAppSearch_MatchesWholeTags_ContinuesPastPagesWithoutTags_AndSkipsMatches()
    {
        var page0 = new[]
        {
            NuGetPackage("untagged", null),           // threw a NullReferenceException before.
            NuGetPackage("hit similar", "game.exe2"), // matched as a substring before.
            NuGetPackage("hit other", "other"),
        };
        var page1 = new[]
        {
            NuGetPackage("hit one", "other, game.exe"), // tag list joined by NuGet.Protocol.
            NuGetPackage("miss", "game.exe"),
            NuGetPackage("hit two", "game.exe"),
        };

        var repository = new Mock<INugetRepository>();
        repository.Setup(r => r.Search(AppId, false, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, bool _, int skip, int _, CancellationToken _) =>
                skip == 0 ? page0 : skip == 1000 ? page1 : Array.Empty<IPackageSearchMetadata>());

        var provider = new NuGetPackageProvider(repository.Object, AppId, false);
        var all = await GetNuGetSearchResults(provider, "", 0, 50);
        Assert.Equal(new[] { "hit one", "miss", "hit two" }, all.Select(x => x.Title));

        // skip counts matching packages, not all packages for the app.
        var secondMatch = await GetNuGetSearchResults(provider, "hit", 1, 1);
        Assert.Equal("hit two", Assert.Single(secondMatch).Title);
    }

    [Fact]
    public async Task IndexSearch_SkipCountsMatches()
    {
        var provider = new IndexPackageProvider(CreatePackageList());
        var result = await provider.SearchAsync("hit", 2, 1);
        Assert.Equal("c hit", Assert.Single(result).Name);
    }

    [Fact]
    public async Task IndexSearch_SortsAllMatchesBeforePaging()
    {
        var provider = new IndexPackageProvider(CreatePackageList());
        var result = await provider.SearchAsync("hit", 0, 1, new SearchOptions() { Sort = SearchSorting.Downloads, SortDescending = true });
        Assert.Equal("c hit", Assert.Single(result).Name);
    }

    [Fact]
    public async Task SearchAllAsync_FailedPageIsNotTreatedAsEndOfResults()
    {
        var provider = new Mock<IDownloadablePackageProvider>();
        provider.Setup(p => p.SearchAsync(It.IsAny<string>(), 0, It.IsAny<int>(), It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IDownloadablePackage[] { new DummyDownloadablePackage() });
        provider.Setup(p => p.SearchAsync(It.IsAny<string>(), It.Is<int>(skip => skip > 0), It.IsAny<int>(), It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("page failed"));

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.Object.SearchAllAsync("", 1));
    }

    [Fact]
    public async Task SearchAllAsync_PassesCancellationToken()
    {
        using var cancellation = new CancellationTokenSource();
        CancellationToken received = default;
        var provider = new Mock<IDownloadablePackageProvider>();
        provider.Setup(p => p.SearchAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .Callback((string _, int _, int _, SearchOptions _, CancellationToken token) => received = token)
            .ReturnsAsync(Array.Empty<IDownloadablePackage>());

        await provider.Object.SearchAllAsync("", 1, 1, cancellation.Token);
        Assert.Equal(cancellation.Token, received);
    }

    [Fact]
    public void NuGetPackageListPath_IsUniquePerUrlAndUriSafe()
    {
        Assert.NotEqual(IndexRoutes.Build.GetNuGetPackageListPath("https://example.com/a/b"), IndexRoutes.Build.GetNuGetPackageListPath("https://example.com/ab"));

        var path = IndexRoutes.Build.GetNuGetPackageListPath("https://example.com/a%20b#c?d");
        var resolved = new Uri(new Uri("https://index.example.com/"), path);
        Assert.Equal("", resolved.Fragment);
        Assert.Equal("", resolved.Query);
        Assert.EndsWith("/Index.json.br", resolved.AbsolutePath);
    }

    [Fact]
    public void NuGetPackageListPath_KeepsFolderNameShortForLongUrls()
    {
        var longUrl = "https://example.com/" + new string('a', 300) + "/index.json";
        var otherUrl = "https://example.com/" + new string('a', 300) + "/other.json";
        var folder = IndexRoutes.Build.GetNuGetPackageListPath(longUrl).Split('/')[2];

        Assert.True(folder.Length <= 255);
        Assert.NotEqual(IndexRoutes.Build.GetNuGetPackageListPath(longUrl), IndexRoutes.Build.GetNuGetPackageListPath(otherUrl));
    }

    [Fact]
    public void UpdateIndexSources_KeepUrlsThatDifferOnlyInPathCase()
    {
        var index = new UpdateIndex();
        index.Sources["NuGet/https://example.com/Feed"] = "a";
        index.Sources["NuGet/https://example.com/feed"] = "b";
        Assert.Equal(2, index.Sources.Count);
    }

    [Fact]
    public void CommunityIndex_LookupsIgnoreCaseAfterDeserialization()
    {
        var json = "{\"IdToApps\":{\"Game.exe\":[{\"AppName\":\"Game\",\"FilePath\":\"game.json.br\"}]},\"HashToAppDictionary\":{\"ABCDEF\":[]}}";
        var index = JsonSerializer.Deserialize<CommunityIndex>(json)!;
        Assert.True(index.IdToApps.ContainsKey("game.EXE"));
        Assert.True(index.HashToAppDictionary.ContainsKey("abcdef"));
    }

    [Fact]
    public void AkavacheCache_RefreshKeyAcceptsQuotesInKey()
    {
        using var folder = new TemporaryFolderAllocation();
        var cache = new AkavacheCache(Path.Combine(folder.FolderPath, "cache.db"));
        try
        {
            cache.RefreshKey("https://example.com/it's.png", TimeSpan.FromDays(1));
        }
        finally
        {
            cache.Shutdown();
        }
    }

    [Fact]
    public async Task PackDownload_CancellationStopsBeforeCreatingFoldersOrFaultingItems()
    {
        using var folder = new TemporaryFolderAllocation();
        var pack = new ReloadedPack()
        {
            Items = new List<ReloadedPackItem>()
            {
                new() { ModId = "first.mod" },
                new() { ModId = "second.mod" },
            }
        };

        var faulted = new List<ReloadedPack.TryDownloadResultForItem>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pack.TryDownloadAsync(folder.FolderPath, faulted,
            new UpdaterData(new List<string>(), new CommonPackageResolverSettings()), null, _ => { }, cancellation.Token));

        Assert.Empty(faulted);
        Assert.False(Directory.Exists(Path.Combine(folder.FolderPath, "first.mod")));
    }

    [Fact]
    public void NuGetMigration_DoesNotResetAnExistingConfig()
    {
        using var folder = new TemporaryFolderAllocation();
        var mod = new PathTuple<ModConfig>(Path.Combine(folder.FolderPath, ModConfig.ConfigFileName), new ModConfig() { ModId = "test.mod" });
        var factory = new NuGetUpdateResolverFactory();
        factory.SetConfiguration(mod, new NuGetUpdateResolverFactory.NuGetConfig() { AllowUpdateFromAnyRepository = false });

        // A legacy nuspec whose deletion failed on an earlier run.
        var nuspecPath = Path.Combine(folder.FolderPath, "test.mod.nuspec");
        File.WriteAllText(nuspecPath, "<package />");

        factory.Migrate(mod, null);

        Assert.True(factory.TryGetConfiguration<NuGetUpdateResolverFactory.NuGetConfig>(mod, out var config));
        Assert.False(config!.AllowUpdateFromAnyRepository);
        Assert.False(File.Exists(nuspecPath));
    }

    [Fact]
    public void GitHubUserConfigMigration_SavesMarkerWithSetting()
    {
        using var folder = new TemporaryFolderAllocation();
        var (mod, userConfig, legacyPath) = CreateGitHubUserConfigMigration(folder.FolderPath);

        new GitHubReleasesUpdateResolverFactory().Migrate(mod, userConfig);

        Assert.False(File.Exists(legacyPath));
        var saved = IConfig<ModUserConfig>.FromPath(userConfig.Path);
        Assert.True(saved.AllowPrereleases);
        Assert.True(saved.PluginData.TryGetValue(GitHubReleasesUpdateResolverFactory.LegacyUserConfigMigratedKey, out bool migrated) && migrated);
    }

    [Fact]
    public void GitHubUserConfigMigration_DoesNotImportAgainOnceMarked()
    {
        using var folder = new TemporaryFolderAllocation();
        var (mod, userConfig, legacyPath) = CreateGitHubUserConfigMigration(folder.FolderPath);

        // An earlier run imported the setting but couldn't remove the legacy file; the user changed it since.
        userConfig.Config.PluginData = new Dictionary<string, object> { [GitHubReleasesUpdateResolverFactory.LegacyUserConfigMigratedKey] = true };
        userConfig.Save();

        new GitHubReleasesUpdateResolverFactory().Migrate(mod, userConfig);

        Assert.False(userConfig.Config.AllowPrereleases);
        Assert.False(IConfig<ModUserConfig>.FromPath(userConfig.Path).AllowPrereleases);
        Assert.False(File.Exists(legacyPath));
    }

    [Fact]
    public void GitHubUserConfigMigration_RetriesWithSameConfigAfterFailedSave()
    {
        using var folder = new TemporaryFolderAllocation();
        var (mod, userConfig, legacyPath) = CreateGitHubUserConfigMigration(folder.FolderPath);
        var factory = new GitHubReleasesUpdateResolverFactory();

        // A file where the user config's folder should be makes the save fail.
        var blocker = Path.GetDirectoryName(userConfig.Path)!;
        File.WriteAllText(blocker, "");
        Assert.ThrowsAny<Exception>(() => factory.Migrate(mod, userConfig));

        // Nothing was saved, so the in-memory config must not claim the import happened.
        Assert.True(File.Exists(legacyPath));
        Assert.False(userConfig.Config.AllowPrereleases);
        Assert.Null(userConfig.Config.PluginData);

        File.Delete(blocker);
        factory.Migrate(mod, userConfig);

        Assert.False(File.Exists(legacyPath));
        var saved = IConfig<ModUserConfig>.FromPath(userConfig.Path);
        Assert.True(saved.AllowPrereleases);
        Assert.True(saved.PluginData.TryGetValue(GitHubReleasesUpdateResolverFactory.LegacyUserConfigMigratedKey, out bool migrated) && migrated);
    }

    private static (PathTuple<ModConfig> mod, PathTuple<ModUserConfig> userConfig, string legacyPath) CreateGitHubUserConfigMigration(string folder)
    {
        var modFolder = Path.Combine(folder, "mod");
        var mod = new PathTuple<ModConfig>(Path.Combine(modFolder, ModConfig.ConfigFileName), new ModConfig() { ModId = "test.mod" });
        var userConfig = new PathTuple<ModUserConfig>(Path.Combine(folder, "user", ModUserConfig.ConfigFileName),
            new ModUserConfig() { ModId = "test.mod", AllowPrereleases = false });

        var legacyPath = GitHubReleasesUpdateResolverFactory.GitHubUserConfig.GetFilePath(modFolder);
        IConfig<GitHubReleasesUpdateResolverFactory.GitHubUserConfig>.ToPath(new() { EnablePrereleases = true }, legacyPath);
        return (mod, userConfig, legacyPath);
    }

    private static PackageList CreatePackageList() => new()
    {
        Packages = new List<Package>()
        {
            new() { Name = "a hit", DownloadCount = 1 },
            new() { Name = "miss", DownloadCount = 100 },
            new() { Name = "b hit", DownloadCount = 5 },
            new() { Name = "c hit", DownloadCount = 10 },
        }
    };

    private static IPackageSearchMetadata NuGetPackage(string title, string? tags)
    {
        var mock = new Mock<IPackageSearchMetadata>();
        mock.SetupGet(p => p.Identity).Returns(new PackageIdentity(title.Replace(' ', '.'), NuGetVersion.Parse("1.0.0")));
        mock.SetupGet(p => p.Title).Returns(title);
        mock.SetupGet(p => p.Tags).Returns(tags!);
        return mock.Object;
    }

    private static async Task<IPackageSearchMetadata[]> GetNuGetSearchResults(NuGetPackageProvider provider, string text, int skip, int take)
    {
        // Converting results into packages needs a live feed, so test the search step on its own.
        var method = typeof(NuGetPackageProvider).GetMethod("GetSearchResults", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<IEnumerable<IPackageSearchMetadata>>)method.Invoke(provider, new object[] { text, skip, take, CancellationToken.None })!;
        return (await task).ToArray();
    }
}
