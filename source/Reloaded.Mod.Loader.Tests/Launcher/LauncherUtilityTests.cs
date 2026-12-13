using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Launcher;

public class LauncherUtilityTests
{
    private static readonly string[] Supported = { "version.dll", "winmm.dll", "dinput8.dll" };

    [Fact]
    public void AsiLoaderPrefersAnImportedDllNameThatIsNotTaken()
    {
        var imports = new[] { "KERNEL32.dll", "VERSION.dll", "DINPUT8.dll" };
        Assert.Equal("dinput8.dll", AsiLoaderDeployer.ChooseLoaderDllName(imports, Supported, name => name == "version.dll"));
        Assert.Equal("version.dll", AsiLoaderDeployer.ChooseLoaderDllName(imports, Supported, _ => false));
    }

    [Fact]
    public void AsiLoaderFallsBackToFirstImportWhenAllNamesAreTaken()
    {
        Assert.Equal("version.dll", AsiLoaderDeployer.ChooseLoaderDllName(new[] { "version.dll", "dinput8.dll" }, Supported, _ => true));
        Assert.Null(AsiLoaderDeployer.ChooseLoaderDllName(new[] { "kernel32.dll" }, Supported, _ => false));
    }

    [Fact]
    public void AsiLoaderBackupDoesNotOverwriteAnEarlierBackup()
    {
        Assert.Equal(@"C:\game\version.dll.bak", AsiLoaderDeployer.GetFreeBackupPath(@"C:\game\version.dll", _ => false));
        var taken = new HashSet<string> { @"C:\game\version.dll.bak", @"C:\game\version.dll.1.bak" };
        Assert.Equal(@"C:\game\version.dll.2.bak", AsiLoaderDeployer.GetFreeBackupPath(@"C:\game\version.dll", taken.Contains));
    }

    [Theory]
    [InlineData("http://example.com/a", "http://example.com/a")]
    [InlineData("HTTPS://example.com/a", "HTTPS://example.com/a")]
    [InlineData("//example.com/a", "http://example.com/a")]
    [InlineData("example.com", "http://example.com")]
    [InlineData("httpbin.org", "http://httpbin.org")]
    [InlineData("file:///C:/Windows/System32/calc.exe", "http://file:///C:/Windows/System32/calc.exe")]
    public void HyperlinksAreKeptOrMadeHttp(string input, string expected)
    {
        Assert.Equal(expected, ProcessExtensions.NormalizeHyperlink(input));
    }
}
