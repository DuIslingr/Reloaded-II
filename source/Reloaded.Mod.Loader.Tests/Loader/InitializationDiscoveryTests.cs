namespace Reloaded.Mod.Loader.Tests.Loader;

// These tests only read the mods folder. The test environment's config services watch it
// and are not thread safe, so creating or deleting mods here can crash the test host.
public class InitializationDiscoveryTests : IDisposable
{
    private readonly TestEnvironmoent _environment = new();

    public void Dispose() => _environment.Dispose();

    [Fact]
    public void LookupsBeforeInitializationShareOneModList()
    {
        using var loader = new Mod.Loader.Loader(true);
        loader.FindMod(_environment.TestModConfigA.ModId, out var first);
        loader.FindMod(_environment.TestModConfigB.ModId, out var second);
        var original = GetConfig(first, _environment.TestModConfigA.ModId);
        Assert.Same(original, GetConfig(second, original.ModId));

        // Callers get their own copy of the list.
        first.Clear();
        loader.LoadForCurrentProcess();
        Assert.Same(original, loader.Manager.GetLoadedMods().Single(x => x.ModConfig.ModId == original.ModId).ModConfig);
    }

    [Fact]
    public void LookupsAfterInitializationReadTheModsFolderAgain()
    {
        using var loader = new Mod.Loader.Loader(true);
        loader.LoadForCurrentProcess();
        loader.FindMod(_environment.TestModConfigA.ModId, out var first);
        loader.FindMod(_environment.TestModConfigA.ModId, out var second);
        Assert.NotSame(GetConfig(first, _environment.TestModConfigA.ModId), GetConfig(second, _environment.TestModConfigA.ModId));
    }

    [Fact]
    public void FailedInitializationDoesNotKeepTheModList()
    {
        using var loader = new Mod.Loader.Loader(true);
        loader.FindMod(_environment.TestModConfigA.ModId, out var before);
        loader.Manager.LoaderApi.OnModLoaderInitialized = () => throw new InvalidOperationException("initialization failed");
        Assert.Throws<InvalidOperationException>(() => loader.LoadForCurrentProcess());

        loader.FindMod(_environment.TestModConfigA.ModId, out var after);
        Assert.NotSame(GetConfig(before, _environment.TestModConfigA.ModId), GetConfig(after, _environment.TestModConfigA.ModId));
    }

    private static ModConfig GetConfig(List<PathTuple<ModConfig>> mods, string modId) => mods.Single(x => x.Config.ModId == modId).Config;
}
