using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class LazyImageConverterTests
{
    [Fact]
    public void ConstructionDefersTheFactoryAndFirstUsePreservesResults()
    {
        var calls = 0;
        var converter = new LazyModPackImageConverter(() => { calls++; return new CopyConverter(); });
        Assert.Equal(0, calls);
        using var output = converter.Convert(new byte[] { 1, 2, 3 }, ".original", out var extension);
        Assert.Equal(new byte[] { 1, 2, 3 }, output.ToArray()); Assert.Equal(".copy", extension);
        using var second = converter.Convert(new byte[] { 4 }, ".original", out _);
        Assert.Equal(1, calls); Assert.Equal(new byte[] { 4 }, second.ToArray());
    }

    [Fact]
    public async Task ConcurrentUseCreatesOneConverter()
    {
        var calls = 0;
        var converter = new LazyModPackImageConverter(() => { Interlocked.Increment(ref calls); return new CopyConverter(); });
        await Task.WhenAll(Enumerable.Range(0, 16).Select(index => Task.Run(() =>
        {
            using var output = converter.Convert(new byte[] { 1 }, ".original", out _);
            Assert.Equal(1, output.Length);
        })));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void FirstUseFailurePropagatesWithoutRepeatedInitialization()
    {
        var expected = new IOException("owned codec initialization failure"); var calls = 0;
        var converter = new LazyModPackImageConverter(() => { calls++; throw expected; });
        Assert.Same(expected, Assert.Throws<IOException>(() => converter.Convert(new byte[] { 1 }, "", out _)));
        Assert.Same(expected, Assert.Throws<IOException>(() => converter.Convert(new byte[] { 1 }, "", out _)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ActualJxlFirstUseRoundTripsOwnedImageOnWorker()
    {
        await Task.Run(() =>
        {
            using var bitmap = new System.Drawing.Bitmap(16, 16);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap)) graphics.Clear(System.Drawing.Color.Blue);
            using var png = new MemoryStream(); bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            var converter = new LazyModPackImageConverter(() => new JxlImageConverter());
            using var output = converter.Convert(png.ToArray(), ".png", out var extension);
            Assert.Equal(".jxl", extension); Assert.Equal(0, output.Position); Assert.True(output.Length > 0);
            using var pipeline = PhotoSauce.MagicScaler.MagicImageProcessor.BuildPipeline(output, new PhotoSauce.MagicScaler.ProcessImageSettings());
            Assert.Equal(16, pipeline.PixelSource.Width); Assert.Equal(16, pipeline.PixelSource.Height);
        });
    }

    private sealed class CopyConverter : Reloaded.Mod.Loader.Update.Interfaces.IModPackImageConverter
    {
        public MemoryStream Convert(Span<byte> source, string originalExtension, out string newExtension)
        { newExtension = ".copy"; return new MemoryStream(source.ToArray()); }
    }
}
