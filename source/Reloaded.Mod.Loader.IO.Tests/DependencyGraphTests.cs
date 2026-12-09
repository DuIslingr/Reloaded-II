using Reloaded.Mod.Loader.IO.Config;
using Xunit;

namespace Reloaded.Mod.Loader.IO.Tests;

public class DependencyGraphTests
{
    private static ModConfig Mod(string id, params string[] dependencies) => new() { ModId = id, ModDependencies = dependencies };

    [Fact]
    public void EmptyRootsDoNotEnumerateTheSuppliedCatalog()
    {
        var enumerations = 0;
        IEnumerable<ModConfig> Unavailable()
        {
            enumerations++;
            yield break;
        }
        var result = ModConfig.GetDependencies(Array.Empty<ModConfig>(), Unavailable());
        Assert.Empty(result.Configurations);
        Assert.Empty(result.MissingConfigurations);
        Assert.Equal(0, enumerations);
    }

    [Fact]
    public void MultipleRootsEnumerateAvailableModsOnce()
    {
        var mods = new[] { Mod("a", "shared"), Mod("b", "shared"), Mod("shared") };
        var enumerations = 0;
        IEnumerable<ModConfig> Available()
        {
            Assert.Equal(1, ++enumerations);
            foreach (var mod in mods) yield return mod;
        }
        var result = ModConfig.GetDependencies(mods.Take(2), Available());
        Assert.Same(mods[2], Assert.Single(result.Configurations));
        Assert.Empty(result.MissingConfigurations);
    }

    [Fact]
    public void DiamondIncludesTransitiveAndMissingDependenciesButNotOptionalOnes()
    {
        var mods = new[] { Mod("a", "b", "c"), Mod("b", "d"), Mod("c", "d", "missing"), Mod("d") };
        mods[0].OptionalDependencies = new[] { "optional" };
        var result = ModConfig.GetDependencies(mods.Take(3), mods);
        Assert.Equal(new[] { "b", "c", "d" }, result.Configurations.Select(m => m.ModId).OrderBy(x => x));
        Assert.Equal("missing", Assert.Single(result.MissingConfigurations));
        Assert.Equal(new[] { "d", "b", "c", "a" }, ModConfig.SortMods(mods).Select(m => m.ModId));
    }

    [Fact]
    public void CyclesAndSelfReferencesRetainLegacyOrder()
    {
        var a = Mod("a", "b"); var b = Mod("b", "a", "b");
        var result = ModConfig.GetDependencies(new[] { a, b }, new[] { a, b });
        Assert.Equal(2, result.Configurations.Count);
        Assert.Empty(result.MissingConfigurations);
        Assert.Equal(new[] { b, a }, ModConfig.SortMods(new[] { a, b }));
    }

    [Fact]
    public void DuplicateIdsUseLastValueCaseInsensitivelyAndKeepFirstPosition()
    {
        var first = Mod("same", "old-missing"); var unrelated = Mod("other"); var last = Mod("SAME", "new-missing");
        var root = Mod("root", "sAmE");
        var mods = new[] { first, unrelated, last };
        var result = ModConfig.GetDependencies(root, mods);
        Assert.Same(last, Assert.Single(result.Configurations));
        Assert.Equal("new-missing", Assert.Single(result.MissingConfigurations));
        Assert.Equal(new[] { last, unrelated }, ModConfig.SortMods(mods));
    }

    [Fact]
    public void ExternalRootKeepsItsOwnDependenciesWhenIdMatchesInstalledMod()
    {
        var root = Mod("a", "b"); var installed = Mod("a", "c");
        var b = Mod("b", "a"); var c = Mod("c", "missing");
        var result = ModConfig.GetDependencies(new[] { root, installed }, new[] { installed, b, c });
        Assert.Equal(new[] { "a", "b", "c" }, result.Configurations.Select(m => m.ModId).OrderBy(x => x));
        Assert.Contains(installed, result.Configurations);
        Assert.Equal("missing", Assert.Single(result.MissingConfigurations));
    }

    [Fact]
    public void MissingIdsRemainCaseSensitiveAndDisconnectedOrderRemainsStable()
    {
        var a = Mod("a", "missing", "MISSING"); var b = Mod("b"); var c = Mod("c", "b");
        var result = ModConfig.GetDependencies(new[] { a, c }, new[] { a, b, c });
        Assert.Equal(2, result.MissingConfigurations.Count);
        Assert.Equal(new[] { a, b, c }, ModConfig.SortMods(new[] { a, c, b }));
    }

    [Fact]
    public void LongChainsDoNotConsumeTheProcessStack()
    {
        var mods = Enumerable.Range(0, 10000).Select(i => Mod(i.ToString(), i == 9999 ? Array.Empty<string>() : new[] { (i + 1).ToString() })).ToArray();
        var result = ModConfig.GetDependencies(mods[0], mods);
        Assert.Equal(9999, result.Configurations.Count);
        Assert.Equal(mods.Reverse(), ModConfig.SortMods(mods));
    }
}
