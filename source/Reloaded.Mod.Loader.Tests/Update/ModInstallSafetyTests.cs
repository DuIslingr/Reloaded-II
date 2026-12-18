using Reloaded.Mod.Loader.Update.Packs;
using Reloaded.Mod.Loader.Update.Providers.Web;
using IOEx = Reloaded.Mod.Loader.IO.Utility.IOEx;
using PackRoutes = Reloaded.Mod.Loader.Update.Packs.Routes;

namespace Reloaded.Mod.Loader.Tests.Update;

/// <summary>
/// Mod IDs from downloaded archives, packs and configs must not escape the folder they are installed into,
/// and replacing an installed mod must not lose it when the replacement fails.
/// </summary>
public class ModInstallSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Reloaded-InstallSafety-" + Guid.NewGuid().ToString("N"));
    private readonly string _mods;
    private readonly string _extract;

    public ModInstallSafetyTests()
    {
        _mods = Path.Combine(_root, "Mods");
        _extract = Path.Combine(_root, "Extract");
        Directory.CreateDirectory(_mods);
        Directory.CreateDirectory(_extract);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (Exception) { /* Best effort. */ }
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("...")]
    [InlineData(". .")]
    [InlineData("/")]
    [InlineData("\\")]
    public void GetChildFolderPath_RejectsNamesThatAreNotAChildFolder(string name)
    {
        Assert.False(IOEx.TryGetChildFolderPath(_mods, name, out _));
        Assert.Throws<ArgumentException>(() => IOEx.GetChildFolderPath(_mods, name));
    }

    [Theory]
    [InlineData("reloaded.sharedlib.hooks", "reloaded.sharedlib.hooks")]
    [InlineData("../escape", "..escape")]
    [InlineData("a/b\\c", "abc")]
    [InlineData("C:\\Windows", "CWindows")]
    public void GetChildFolderPath_ReturnsDirectChild(string name, string expectedFolderName)
    {
        var result = IOEx.GetChildFolderPath(_mods, name);
        Assert.Equal(Path.Combine(_mods, expectedFolderName), result);
        Assert.Equal(Path.GetFullPath(_mods), Path.GetDirectoryName(Path.GetFullPath(result)));
    }

    [Fact]
    public void ForceValidFilePath_RemovesSeparators()
    {
        Assert.Equal("ab", IOEx.ForceValidFilePath("a/b"));
        Assert.Equal("ab", IOEx.ForceValidFilePath("a\\b"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("")]
    public async Task CopyPackages_RejectsModIdOutsideModsFolder_WithoutDeletingAnything(string modId)
    {
        var sentinelAbove = Path.Combine(_root, "keep.txt");
        var sentinelInMods = Path.Combine(_mods, "keep.txt");
        File.WriteAllText(sentinelAbove, "keep");
        File.WriteAllText(sentinelInMods, "keep");
        WriteMod(Path.Combine(_extract, "evil"), modId, "evil.dll");

        await Assert.ThrowsAsync<ArgumentException>(() => WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(_mods, _extract, default));

        Assert.True(File.Exists(sentinelAbove));
        Assert.True(File.Exists(sentinelInMods));
        Assert.False(File.Exists(Path.Combine(_root, "evil.dll")));
        Assert.False(File.Exists(Path.Combine(_mods, "evil.dll")));
    }

    [Fact]
    public async Task CopyPackages_ChecksEveryModIdBeforeInstallingAny()
    {
        WriteMod(Path.Combine(_extract, "a"), "good.mod", "good.dll");
        WriteMod(Path.Combine(_extract, "b"), "..", "evil.dll");

        await Assert.ThrowsAsync<ArgumentException>(() => WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(_mods, _extract, default));
        Assert.False(Directory.Exists(Path.Combine(_mods, "good.mod")));
    }

    [Fact]
    public async Task CopyPackages_ReplacesExistingMod()
    {
        var installed = Path.Combine(_mods, "test.mod");
        WriteMod(installed, "test.mod", "old.dll");
        WriteMod(Path.Combine(_extract, "new"), "test.mod", "new.dll");

        var result = await WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(_mods, _extract, default);

        Assert.Equal(installed, result);
        Assert.True(File.Exists(Path.Combine(installed, "new.dll")));
        Assert.False(File.Exists(Path.Combine(installed, "old.dll")));
        Assert.Equal(new[] { installed }, Directory.GetDirectories(_mods));
    }

    [Fact]
    public void ReplaceDirectory_KeepsExistingModWhenItCannotBeMoved()
    {
        if (!OperatingSystem.IsWindows())
            return; // Relies on Windows refusing to rename a folder with an open file.

        var installed = Path.Combine(_mods, "test.mod");
        WriteMod(installed, "test.mod", "old.dll");
        var source = Path.Combine(_extract, "new");
        WriteMod(source, "test.mod", "new.dll");

        using (new FileStream(Path.Combine(installed, "old.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.ThrowsAny<Exception>(() => WebDownloadablePackage.ReplaceDirectory(source, installed));
            Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
        }

        Assert.True(File.Exists(Path.Combine(installed, "old.dll")));
        Assert.False(File.Exists(Path.Combine(installed, "new.dll")));
        Assert.Equal(new[] { installed }, Directory.GetDirectories(_mods));
    }

    [Fact]
    public void ModDiscovery_IgnoresLeftoverInstallFolders()
    {
        var installed = Path.Combine(_mods, "test.mod");
        WriteMod(installed, "test.mod", "new.dll");
        WriteMod(Path.Combine(_mods, ModInstallFolders.GetBackupFolderName()), "test.mod", "old.dll");
        WriteMod(Path.Combine(_mods, ModInstallFolders.GetStagingFolderName()), "other.mod", "partial.dll");

        var mods = ModConfig.GetAllMods(_mods);

        Assert.Equal(new[] { Path.Combine(installed, ModConfig.ConfigFileName) }, mods.Select(x => x.Path));
    }

    [Theory]
    [InlineData(".reloaded-old-abcd1234.xyz", true)]
    [InlineData(".reloaded-installing-abcd1234.xyz", true)]
    [InlineData(".foo.old-abcd1234.xyz", false)]
    [InlineData("reloaded-old-abcd1234.xyz", false)]
    [InlineData(".test.mod", false)]
    [InlineData("test.mod", false)]
    public void ModInstallFolders_RecognisesOnlyItsOwnNames(string name, bool expected)
    {
        Assert.Equal(expected, ModInstallFolders.IsTemporaryFolderName(name));
    }

    [Fact]
    public void ModInstallFolders_NamesAreShortAndNeverAcceptedAsModFolders()
    {
        foreach (var name in new[] { ModInstallFolders.GetStagingFolderName(), ModInstallFolders.GetBackupFolderName() })
        {
            Assert.True(ModInstallFolders.IsTemporaryFolderName(name));
            Assert.True(name.Length <= 40);
            Assert.False(IOEx.TryGetChildFolderPath(_mods, name, out _));
        }
    }

    [Fact]
    public void ModDiscovery_KeepsModsWhoseIdLooksLikeAnOldTemporaryName()
    {
        var installed = IOEx.GetChildFolderPath(_mods, ".foo.old-abcd1234.xyz");
        WriteMod(installed, ".foo.old-abcd1234.xyz", "mod.dll");

        var mods = ModConfig.GetAllMods(_mods);

        Assert.Equal(new[] { Path.Combine(installed, ModConfig.ConfigFileName) }, mods.Select(x => x.Path));
    }

    [Fact]
    public async Task ReloadedPack_RejectsModIdOutsideOutputFolder()
    {
        var output = Path.Combine(_root, "PackOut");
        var pack = new ReloadedPack();
        var items = new List<ReloadedPackItem>
        {
            new() { Name = "Up", ModId = ".." },
            new() { Name = "Sideways", ModId = "../escaped" },
        };
        var faulted = new List<ReloadedPack.TryDownloadResultForItem>();

        await pack.TryDownloadAsync(output, items, faulted, new UpdaterData(new List<string>(), new CommonPackageResolverSettings()), null, _ => { });

        Assert.Equal(2, faulted.Count);
        Assert.Contains("Invalid mod ID", faulted[0].Result.FailReason);
        Assert.False(Directory.Exists(Path.Combine(_root, "escaped")));
        Assert.False(File.Exists(Path.Combine(_root, ModConfig.ConfigFileName)));
    }

    [Fact]
    public void UserConfigFolder_RejectsModIdOutsideConfigFolder()
    {
        Assert.Throws<ArgumentException>(() => ModUserConfig.GetUserConfigFolderForMod("..", _mods));
        Assert.Equal(Path.Combine(_mods, "test.mod"), ModUserConfig.GetUserConfigFolderForMod("test.mod", _mods));
    }

    [Fact]
    public void Decompress_ThrowsWhenOutputExceedsLimit()
    {
        var compressed = Compression.Compress(new byte[1024 * 1024]);

        Assert.Equal(1024 * 1024, Compression.DecompressToStream(new MemoryStream(compressed), 1024 * 1024).Length);
        Assert.Throws<InvalidDataException>(() => Compression.DecompressToStream(new MemoryStream(compressed), 1024 * 1024 - 1));
    }

    [Fact]
    public void ReloadedPackReader_ReadsActualEntryContents()
    {
        using var packStream = new MemoryStream();
        using (var archive = new ZipArchive(packStream, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry(PackRoutes.Config).Open()))
                writer.Write(JsonSerializer.Serialize(new ReloadedPack { Name = "Pack" }));

            using var image = archive.CreateEntry(PackRoutes.GetImagePath("a.png")).Open();
            image.Write(new byte[] { 1, 2, 3 });
        }

        packStream.Position = 0;
        var reader = new ReloadedPackReader(packStream);
        Assert.Equal("Pack", reader.Pack.Name);
        Assert.Equal(new byte[] { 1, 2, 3 }, reader.GetImage("a.png"));
    }

    [Fact]
    public void ThrowIfAnyTargetFileInUse_ThrowsForLockedFile()
    {
        if (!OperatingSystem.IsWindows())
            return; // Needs mandatory file locks.

        var package = Path.Combine(_root, "Package");
        Directory.CreateDirectory(Path.Combine(package, "sub"));
        File.WriteAllText(Path.Combine(package, "sub", "mod.dll"), "new");
        File.WriteAllText(Path.Combine(package, "only-in-package.txt"), "new");
        Directory.CreateDirectory(Path.Combine(_mods, "sub"));
        var installedDll = Path.Combine(_mods, "sub", "mod.dll");
        File.WriteAllText(installedDll, "old");

        Updater.ThrowIfAnyTargetFileInUse(package, _mods);
        using (new FileStream(installedDll, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => Updater.ThrowIfAnyTargetFileInUse(package, _mods));
    }

    private static void WriteMod(string folder, string modId, string fileName)
    {
        Directory.CreateDirectory(folder);
        IConfig<ModConfig>.ToPath(new ModConfig { ModId = modId }, Path.Combine(folder, ModConfig.ConfigFileName));
        File.WriteAllText(Path.Combine(folder, fileName), modId);
    }
}
