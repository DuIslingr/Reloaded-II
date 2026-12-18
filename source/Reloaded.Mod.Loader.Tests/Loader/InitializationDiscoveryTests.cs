namespace Reloaded.Mod.Loader.Tests.Loader;

public class InitializationDiscoveryTests : IDisposable
{
    private readonly TestEnvironmoent _environment = new();
    private readonly List<string> _folders = new();
    public InitializationDiscoveryTests()
    {
        // Discovery counters belong to the loader operation, not launcher watcher traffic.
        _environment.UserConfigService.Dispose();
        _environment.ModConfigService.Dispose();
    }
    public void Dispose()
    {
        foreach (var folder in _folders) Directory.Delete(folder, true);
        _environment.Dispose();
    }

    [Fact]
    public void HookLookupAndApplicationLoadReuseParsedConfigsAndReportBadFileOnce()
    {
        var badPath = NewPath(); File.WriteAllText(badPath, "{");
        var failures = 0;
        void Observe(string path, Exception _) { if (path == badPath) Interlocked.Increment(ref failures); }
        ConfigReadDiagnostics.ReadFailed += Observe;
        try
        {
            using var loader = new Mod.Loader.Loader(true);
            loader.FindMod(_environment.TestModConfigA.ModId, out var first);
            loader.FindMod(_environment.TestModConfigB.ModId, out var second);
            var original = first.Single(x => x.Config.ModId == _environment.TestModConfigA.ModId).Config;
            Assert.Same(original, second.Single(x => x.Config.ModId == original.ModId).Config);
            first.Clear();
            loader.LoadForAppConfig(Mod.Loader.Loader.FindThisApplication(loader.LoaderConfig, out _));
            Assert.Equal(1, failures);
            Assert.Same(original, loader.Manager.GetLoadedMods().Single(x => x.ModConfig.ModId == original.ModId).ModConfig);
            loader.FindMod(_environment.TestModConfigC.ModId, out var fresh);
            Assert.NotSame(first, fresh);
            Assert.Equal(2, failures);
        }
        finally { ConfigReadDiagnostics.ReadFailed -= Observe; }
    }

    [Fact]
    public void RuntimeLoadSeesModsInstalledAfterInitialization()
    {
        using var loader = new Mod.Loader.Loader(true);
        loader.LoadForAppConfig(Mod.Loader.Loader.FindThisApplication(loader.LoaderConfig, out _));
        var config = InstallAssetMod();
        loader.LoadMod(config.ModId);
        Assert.True(loader.Manager.IsModLoaded(config.ModId));
    }

    [Fact]
    public void InitializationFailureReleasesDiscoverySnapshot()
    {
        using var loader = new Mod.Loader.Loader(true);
        loader.FindMod(_environment.TestModConfigA.ModId, out _);
        loader.Manager.LoaderApi.OnModLoaderInitialized = () => throw new InvalidOperationException("owned initialization failure");
        Assert.Throws<InvalidOperationException>(() => loader.LoadForAppConfig(Mod.Loader.Loader.FindThisApplication(loader.LoaderConfig, out _)));
        var config = InstallAssetMod();
        Assert.Equal(config.ModId, loader.FindMod(config.ModId, out _).Config.ModId);
    }

    private ModConfig InstallAssetMod()
    {
        var config = new ModConfig { ModId = "owned.discovery." + Guid.NewGuid().ToString("N"), ModDll = "" };
        IConfig<ModConfig>.ToPath(config, NewPath());
        return config;
    }
    private string NewPath()
    {
        var folder = Path.Combine(_environment.TestConfig.GetModConfigDirectory(), "owned-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder); _folders.Add(folder);
        return Path.Combine(folder, ModConfig.ConfigFileName);
    }
}
