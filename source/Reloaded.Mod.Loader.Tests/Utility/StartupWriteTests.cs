using Microsoft.Win32;
using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class StartupWriteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-startup-writes-" + Guid.NewGuid().ToString("N"));
    public StartupWriteTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    private string PathForConfig => Path.Combine(_root, "ReloadedII.json");
    private LoaderConfig Config()
    {
        var config = new LoaderConfig
        {
            ApplicationConfigDirectory = Path.Combine(_root, "Apps"), ModConfigDirectory = Path.Combine(_root, "Mods"),
            ModUserConfigDirectory = Path.Combine(_root, "Users"), PluginConfigDirectory = Path.Combine(_root, "Plugins"),
            MiscConfigDirectory = Path.Combine(_root, "Misc")
        };
        foreach (var folder in new[] { "Apps", "Mods", "Users", "Plugins", "Misc" }) Directory.CreateDirectory(Path.Combine(_root, folder));
        return config;
    }

    [Fact]
    public async Task UnchangedSettingsPreserveBytesAndWriteTimestamp()
    {
        var config = Config(); IConfig<LoaderConfig>.ToPath(config, PathForConfig);
        var bytes = File.ReadAllBytes(PathForConfig); var timestamp = new DateTime(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(PathForConfig, timestamp);
        Assert.False(await StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig));
        Assert.Equal(bytes, File.ReadAllBytes(PathForConfig)); Assert.Equal(timestamp, File.GetLastWriteTimeUtc(PathForConfig));
    }

    [Fact]
    public async Task MissingAndChangedSettingsWriteOnce()
    {
        var config = Config(); Assert.True(await StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig));
        config.ShowConsole = !config.ShowConsole;
        Assert.True(await StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig));
        Assert.Equal(config.ShowConsole, JsonSerializer.Deserialize<LoaderConfig>(File.ReadAllText(PathForConfig))!.ShowConsole);
        Assert.False(await StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig));
    }

    [Fact]
    public async Task RuntimeOnlyPortableModeDoesNotCauseARewrite()
    {
        var config = Config(); IConfig<LoaderConfig>.ToPath(config, PathForConfig);
        config.UsePortableMode = true;
        Assert.False(await StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig));
    }

    [Fact]
    public async Task RawComparisonDoesNotHidePendingFeedMigration()
    {
        const string oldFeed = "http://167.71.128.50:5000/v3/index.json";
        var config = Config(); config.NuGetFeeds = new[] { new Reloaded.Mod.Loader.IO.Config.Structs.NugetFeed("old", oldFeed) };
        IConfig<LoaderConfig>.ToPath(config, PathForConfig);
        var migrated = IConfig<LoaderConfig>.FromPath(PathForConfig);
        Assert.NotEqual(oldFeed, migrated.NuGetFeeds.Single().URL);
        Assert.True(await StartupWrites.SaveLoaderConfigIfChangedAsync(migrated, PathForConfig));
        Assert.DoesNotContain(oldFeed, File.ReadAllText(PathForConfig));
        Assert.False(await StartupWrites.SaveLoaderConfigIfChangedAsync(migrated, PathForConfig));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{ broken")]
    public async Task InvalidSettingsFailWithPathAndPreserveOriginal(string text)
    {
        var config = Config(); File.WriteAllText(PathForConfig, text);
        var error = await Assert.ThrowsAsync<JsonException>(() => StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig));
        Assert.Contains(PathForConfig, error.Message); Assert.Equal(text, File.ReadAllText(PathForConfig));
    }

    [Fact]
    public async Task PreCancellationDoesNotCreateAFile()
    {
        var config = Config(); using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartupWrites.SaveLoaderConfigIfChangedAsync(config, PathForConfig, cancel.Token));
        Assert.False(File.Exists(PathForConfig));
    }

    [Fact]
    public void RegistryValuesAreCreatedChangedAndSkippedWhenAlreadyCorrect()
    {
        WithRegistry(root =>
        {
            Assert.True(StartupWrites.SetStringValueIfChanged(root, "protocol", "", "URL:owned"));
            Assert.True(StartupWrites.SetStringValueIfChanged(root, "protocol", "URL Protocol", ""));
            Assert.False(StartupWrites.SetStringValueIfChanged(root, "protocol", "", "URL:owned"));
            Assert.False(StartupWrites.SetStringValueIfChanged(root, "protocol", "URL Protocol", ""));
            Assert.True(StartupWrites.SetStringValueIfChanged(root, @"protocol\shell\open\command", "", "\"owned.exe\" --pack \"%1\""));
            Assert.False(StartupWrites.SetStringValueIfChanged(root, @"protocol\shell\open\command", "", "\"owned.exe\" --pack \"%1\""));
            Assert.True(StartupWrites.SetStringValueIfChanged(root, "protocol", "", "URL:changed"));
            using var key = root.OpenSubKey("protocol"); Assert.Equal("URL:changed", key!.GetValue(""));
        });
    }

    [Fact]
    public void MatchingRegistryTextWithWrongKindIsCorrected()
    {
        WithRegistry(root =>
        {
            using (var key = root.CreateSubKey("protocol")) key.SetValue("", "%owned%", RegistryValueKind.ExpandString);
            Assert.True(StartupWrites.SetStringValueIfChanged(root, "protocol", "", "%owned%"));
            using var result = root.OpenSubKey("protocol"); Assert.Equal(RegistryValueKind.String, result!.GetValueKind(""));
        });
    }

    [Fact]
    public void MatchingRegistryValueNeedsNoWritableHandle()
    {
        WithRegistry(root =>
        {
            StartupWrites.SetStringValueIfChanged(root, "protocol", "", "same");
            using var readOnly = Registry.CurrentUser.OpenSubKey(root.Name.Substring("HKEY_CURRENT_USER\\".Length));
            Assert.False(StartupWrites.SetStringValueIfChanged(readOnly!, "protocol", "", "same"));
        });
    }

    private static void WithRegistry(Action<RegistryKey> action)
    {
        var path = @"Software\Reloaded-II-Test-" + Guid.NewGuid().ToString("N");
        try { using var root = Registry.CurrentUser.CreateSubKey(path, true); action(root); }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, false); }
    }
}
