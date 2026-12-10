using NetCoreInstallChecker.Structs.Config;
using NuGet.Versioning;
using Xunit;

namespace Reloaded.Mod.Installer.DependencyInstaller.Tests;

public sealed class Runtime11CompatibilityTests
{
    [Theory]
    [InlineData("9.0.23", false)]
    [InlineData("10.0.16", false)]
    [InlineData("11.0.0", false)]
    [InlineData("11.0.1", true)]
    [InlineData("11.0.2", true)]
    [InlineData("11.1.0", true)]
    [InlineData("12.0.0", false)]
    public void RuntimeConfigUsesTheRequestedMajorAndMinimumPatch(string installed, bool expected)
    {
        var options = RuntimeOptions.FromJson("""
            {"runtimeOptions":{"tfm":"net11.0","rollForward":"Minor","framework":
              {"name":"Microsoft.NETCore.App","version":"11.0.1"}}}
            """);
        var framework = Assert.Single(options.GetAllFrameworks());
        Assert.Equal(new NuGetVersion("11.0.1"), framework.NuGetVersion);
        var policy = NetCoreInstallChecker.Interfaces.RollForwardPolicy.GetPolicy(options.RollForward);
        var supported = NetCoreInstallChecker.Interfaces.RollForwardPolicy.TryGetSupportedVersion(
            policy, framework.NuGetVersion, new[] { new NuGetVersion(installed) }, out _);
        Assert.Equal(expected, supported);
    }
}
