namespace Reloaded.Mod.Loader.Tests.IO;

public class PeParserTests
{
    [Fact]
    public void DisposalLeavesCallerProvidedStreamOpen()
    {
        using var stream = new MemoryStream(File.ReadAllBytes("HelloWorld64.exe"));
        var parser = new BasicPeParser(stream, false);
        parser.Dispose(); parser.Dispose();
        Assert.True(stream.CanRead); stream.Position = 0;
        Assert.Equal((byte)'M', stream.ReadByte());
    }

    [Fact]
    public void DisposalReleasesExecutableBeforeGarbageCollection()
    {
        var path = Path.Combine(Path.GetTempPath(), "reloaded-pe-" + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy("HelloWorld64.exe", path);
        try
        {
            using (var parser = new BasicPeParser(path)) Assert.NotEmpty(parser.GetImportDescriptorNames());
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.Length > 0);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CanParsePEFile_32()
    {
        using var parser = new BasicPeParser("HelloWorld32.exe");

        Assert.True(parser.Is32BitHeader);
        Assert.Equal(5, parser.ImageSectionHeaders.Length);
        Assert.Equal(8, parser.ImportDescriptors.Length);
        Assert.Equal(16, parser.DataDirectories.Length);

        Assert.Equal(0x14C, parser.FileHeader.Machine);
        Assert.Equal(5, parser.FileHeader.NumberOfSections);

        Assert.Equal("KERNEL32.DLL", parser.GetImportDescriptorNames().Last(), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void CanParsePEFile_64()
    {
        using var parser = new BasicPeParser("HelloWorld64.exe");

        Assert.False(parser.Is32BitHeader);
        Assert.Equal(4, parser.ImageSectionHeaders.Length);
        Assert.Equal(9, parser.ImportDescriptors.Length);
        Assert.Equal(16, parser.DataDirectories.Length);

        Assert.Equal(0x8664, parser.FileHeader.Machine);
        Assert.Equal(4, parser.FileHeader.NumberOfSections);

        Assert.Equal("KERNEL32.DLL", parser.GetImportDescriptorNames().Last(), StringComparer.OrdinalIgnoreCase);
    }
}
