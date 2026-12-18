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

    [Theory]
    [InlineData(@"\\?\C:\Games\game.exe", @"C:\Games\game.exe")]
    [InlineData(@"\\?\UNC\server\share\game.exe", @"\\server\share\game.exe")]
    [InlineData(@"C:\Games\game.exe", @"C:\Games\game.exe")]
    public void DevicePrefixRemovalKeepsNetworkPathsAbsolute(string input, string expected)
    {
        Assert.Equal(expected, SymlinkResolver.RemoveDevicePrefix(input));
    }

    [Fact]
    public void TrashNameFitsTheFileNameLimitWithoutSplittingCharacters()
    {
        var id = Guid.NewGuid();
        Assert.Equal("mod-" + id.ToString("N"), ModTrash.GetTrashName("mod", id));

        var longName = string.Concat(Enumerable.Repeat("\U0001F600é", 100));
        var name = ModTrash.GetTrashName(longName, id);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(name + ".trashinfo") <= 255);
        Assert.EndsWith("-" + id.ToString("N"), name);
        Assert.StartsWith(name.Substring(0, name.Length - 33), longName);
        Assert.False(char.IsHighSurrogate(name[name.Length - 34]));
    }

    [Fact]
    public void LogsAreDeletedOnlyAfterTheArchiveIsWritten()
    {
        var root = Path.Combine(Path.GetTempPath(), "reloaded-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = Path.Combine(root, "old.txt");
            File.WriteAllText(log, "log");
            File.SetLastWriteTime(log, DateTime.Now.AddDays(-2));
            var archive = Path.Combine(root, "archive", "logs.zip");
            using (var compressor = new LogFileCompressor(archive))
            {
                compressor.AddFiles(root, TimeSpan.FromHours(1));
                Assert.True(File.Exists(log));
            }

            Assert.False(File.Exists(log));
            using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
            Assert.Single(zip.Entries, entry => entry.Name == "old.txt");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CorruptLogArchiveDoesNotStayLocked()
    {
        var root = Path.Combine(Path.GetTempPath(), "reloaded-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archive = Path.Combine(root, "logs.zip");
            File.WriteAllText(archive, "not a zip");
            Assert.ThrowsAny<Exception>(() => new LogFileCompressor(archive));
            File.Delete(archive);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void EditingDependenciesKeepsOnesThatAreNotInstalled()
    {
        var original = new[] { "missing.mod", "installed.off", "Installed.On" };
        var listed = new[] { ("installed.off", false), ("installed.on", true), ("newly.added", true), ("unrelated", false) };
        Assert.Equal(new[] { "missing.mod", "Installed.On", "newly.added" },
            Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog.EditModDialogViewModel.MergeDependencies(original, listed));
    }

    [Fact]
    public void EditingDependenciesKeepsOneTickedInAnyOfTwoRowsWithTheSameId()
    {
        var listed = new[] { ("dep.mod", false), ("DEP.MOD", true), ("other.mod", false), ("OTHER.MOD", false) };
        Assert.Equal(new[] { "dep.mod" },
            Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog.EditModDialogViewModel.MergeDependencies(new[] { "dep.mod", "other.mod" }, listed));
    }
}
