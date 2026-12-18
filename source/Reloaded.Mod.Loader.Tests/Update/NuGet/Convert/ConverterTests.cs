namespace Reloaded.Mod.Loader.Tests.Update.NuGet.Convert;

public class ConverterTests
{
    private static string TestArchiveFile = "HeroesControllerPostProcess.zip";
    private static string TestArchiveFileBad = "HeroesControllerPostProcessBad.zip"; // Has folder in root.

    [Fact]
    public async Task TryConvertBad()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await Converter.FromArchiveFileAsync(TestArchiveFileBad, Environment.CurrentDirectory));
    }

    [Fact]
    public async Task TryConvert()
    {
        var converted = await Converter.FromArchiveFileAsync(TestArchiveFile, Environment.CurrentDirectory);

        Assert.True(File.Exists(converted));
        Assert.True(IsZipValid(converted));
    }

    [Fact]
    public async Task TryConvertRejectsEntriesOutsideFolder()
    {
        using var folder = new TemporaryFolderAllocation();
        var archivePath = Path.Combine(folder.FolderPath, "Traversal.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            using (var config = new StreamWriter(archive.CreateEntry("ModConfig.json").Open()))
                config.Write("{}");

            using (var escape = new StreamWriter(archive.CreateEntry("../escaped.txt").Open()))
                escape.Write("outside");
        }

        var outputFolder = Path.Combine(folder.FolderPath, "Output");
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Converter.FromArchiveFileAsync(archivePath, outputFolder));
    }

    private static bool IsZipValid(string path)
    {
        using var zipFile = ZipFile.OpenRead(path);
        return zipFile.Entries.FirstOrDefault(x => x.Name.Contains("ModConfig.json")) != null;
    }
}