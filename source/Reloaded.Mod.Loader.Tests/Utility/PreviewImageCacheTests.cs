using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Reloaded.Mod.Launcher.Lib.Utility;
using Xunit.Abstractions;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class PreviewImageCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-image-" + Guid.NewGuid());
    private readonly ITestOutputHelper _output;
    public PreviewImageCacheTests(ITestOutputHelper output) { _output = output; Directory.CreateDirectory(_root); }
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData(4096, 3072)] [InlineData(100, 4000)] [InlineData(1, 4000)] [InlineData(24, 16)]
    public async Task DecodeBoundsBothDimensionsPreservesShapeAndReleasesTheFile(int width, int height)
    {
        var path = WriteImage(width, height); using var cache = new PreviewImageCache();
        var image = cache.GetFile(path, 512);
        Assert.InRange(image.PixelWidth, 1, Math.Min(width, 512)); Assert.InRange(image.PixelHeight, 1, Math.Min(height, 512));
        Assert.True(image.IsFrozen);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        await Task.Run(() => image.CopyPixels(new byte[image.PixelWidth * image.PixelHeight * 4], image.PixelWidth * 4, 0));
        if (width == 24) { Assert.Equal(width, image.PixelWidth); Assert.Equal(height, image.PixelHeight); }
    }

    [Fact]
    public async Task ConcurrentReadsAndRepeatedBindingsReuseTheFrozenImage()
    {
        var path = WriteImage(800, 600); using var cache = new PreviewImageCache();
        var images = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => cache.GetFile(path))));
        Assert.All(images, image => Assert.Same(images[0], image));
    }

    [Fact]
    public void FileChangesAndRequestedResolutionInvalidateTheCachedImage()
    {
        var path = WriteImage(800, 600); using var cache = new PreviewImageCache();
        var original = cache.GetFile(path); var smaller = cache.GetFile(path, 128);
        Assert.NotSame(original, smaller); Assert.Equal(128, smaller.PixelWidth);
        WriteImage(64, 32, path); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(1));
        var edited = cache.GetFile(path); Assert.NotSame(original, edited); Assert.Equal(64, edited.PixelWidth);
    }

    [Fact]
    public void ByteCacheKeysIncludeContentAndBudgetDoesNotRetainOversizedImages()
    {
        var first = File.ReadAllBytes(WriteImage(80, 40)); var second = File.ReadAllBytes(WriteImage(40, 80));
        using var cache = new PreviewImageCache(); var uri = new Uri("https://example.invalid/owned.png");
        var image = cache.GetBytes(uri, first); Assert.Same(image, cache.GetBytes(uri, first));
        Assert.NotSame(image, cache.GetBytes(uri, second));
        using var tiny = new PreviewImageCache(1);
        Assert.NotSame(tiny.GetBytes(uri, first), tiny.GetBytes(uri, first));
    }

    [Fact]
    public void AssociatedIconExtractionIsCachedWithoutReadingTheExecutableAsAnImage()
    {
        var path = Path.Combine(_root, "owned.exe"); File.WriteAllText(path, "owned metadata key"); var calls = 0;
        using var cache = new PreviewImageCache();
        BitmapSource Extract() { calls++; return BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4); }
        Assert.Same(cache.GetFileIcon(path, Extract), cache.GetFileIcon(path, Extract)); Assert.Equal(1, calls);
        File.AppendAllText(path, "updated"); cache.GetFileIcon(path, Extract); Assert.Equal(2, calls);
    }

    [Fact]
    public void FullSizeDecodeBaseline() => Measure(false);

    [Fact]
    public void BoundedCachedDecodeMeasurement() => Measure(true);

    private void Measure(bool bounded)
    {
        var path = WriteImage(4096, 3072); using var cache = new PreviewImageCache(); var rows = new List<object>();
        for (var i = 0; i < 5; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); // Outside both timing arms; avoid retaining prior full-frame native buffers.
            var allocated = GC.GetTotalAllocatedBytes(true); var watch = Stopwatch.StartNew();
            BitmapSource image;
            if (bounded) image = cache.GetFile(path);
            else
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var full = new BitmapImage(); full.BeginInit(); full.CacheOption = BitmapCacheOption.OnLoad; full.StreamSource = stream; full.EndInit(); full.Freeze(); image = full;
            }
            watch.Stop();
            rows.Add(new { iteration = i, elapsedMs = watch.Elapsed.TotalMilliseconds, allocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated,
                width = image.PixelWidth, height = image.PixelHeight, decodedPixelBytes = (long)image.PixelWidth * image.PixelHeight * 4 });
        }
        _output.WriteLine("RELOADED_IMAGE_DECODE " + JsonSerializer.Serialize(new { bounded, rows }));
    }

    private string WriteImage(int width, int height, string path = null)
    {
        path ??= Path.Combine(_root, Guid.NewGuid() + ".png"); var stride = width * 4; var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = (byte)(i % 251); pixels[i + 1] = 80; pixels[i + 2] = 160; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write); encoder.Save(file); return path;
    }
}
