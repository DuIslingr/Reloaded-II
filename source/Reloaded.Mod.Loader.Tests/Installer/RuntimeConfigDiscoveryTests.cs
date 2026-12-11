using RuntimeDependencyInstaller = Reloaded.Mod.Installer.DependencyInstaller.DependencyInstaller;

namespace Reloaded.Mod.Loader.Tests.Installer;

public sealed class RuntimeConfigDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-installer-tests-" + Guid.NewGuid().ToString("N"));
    public RuntimeConfigDiscoveryTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("Apps")]
    [InlineData("mods")]
    [InlineData("Plugins")]
    [InlineData("USER")]
    [InlineData("Theme")]
    [InlineData("Assets")]
    public void ExistingExcludedTreesAreSkippedCaseInsensitively(string folder)
    {
        Write(folder + "/nested/ignored.runtimeconfig.json");
        var expected = Write("Loader/x64/loader.runtimeconfig.json");
        Assert.Equal(expected, Assert.Single(RuntimeDependencyInstaller.EnumerateRuntimeConfigs(_root)));
    }

    [Fact]
    public void LauncherLoaderAndOtherNestedLayoutsRemainDiscoverable()
    {
        var expected = new[]
        {
            Write("launcher.runtimeconfig.json"), Write("Loader/x86/loader.runtimeconfig.json"),
            Write("Updater/net9/updater.runtimeconfig.json"), Write("Other/Mods/allowed.runtimeconfig.json")
        };
        Write("not-a-runtime.json"); Write("backup.runtimeconfig.json.bak"); Write("upper.RUNTIMEconfig.JSON");
        Assert.Equal(expected.OrderBy(x => x), RuntimeDependencyInstaller.EnumerateRuntimeConfigs(_root).OrderBy(x => x));
    }

    [Fact]
    public void TrailingSeparatorAndRelativeRootHaveTheSameResults()
    {
        var expected = Write("launcher.runtimeconfig.json");
        Assert.Equal(expected, Assert.Single(RuntimeDependencyInstaller.EnumerateRuntimeConfigs(_root + Path.DirectorySeparatorChar)));
        Assert.Equal(expected, Assert.Single(RuntimeDependencyInstaller.EnumerateRuntimeConfigs(Path.GetRelativePath(Environment.CurrentDirectory, _root))));
    }

    [Fact]
    public void MissingRootStillReportsTheFilesystemError()
    {
        Assert.Throws<DirectoryNotFoundException>(() => RuntimeDependencyInstaller.EnumerateRuntimeConfigs(Path.Combine(_root, "missing")).ToArray());
    }

    private string Write(string relative)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "{}");
        return path;
    }
}
