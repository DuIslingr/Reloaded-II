using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Reloaded.Mod.Launcher.Converters;
using Reloaded.Mod.Launcher.Lib.Models.Model.Dialog;
using Reloaded.Mod.Launcher.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class PackPreviewRequestTests
{
    [Fact]
    public async Task CaptionedPreviewRetainsBitmapImageCompatibilityWithoutTheFullBmpBuffer()
    {
        using var source = Png(1600, 800); var data = source.ToArray();
        var factory = typeof(Reloaded.Mod.Launcher.Misc.Imaging).GetMethod("PackPreviewBitmap", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var image = Assert.IsType<BitmapImage>(await Task.Run(() => factory.Invoke(null, new object[] { data, 1024 })));
        Assert.True(image.IsFrozen); Assert.Equal(1024, image.PixelWidth); Assert.Equal(512, image.PixelHeight);
        if (image.StreamSource is MemoryStream retained && retained.TryGetBuffer(out var buffer))
            Assert.True(buffer.Array.Length < 1600 * 800 * 4);
    }

    [Fact]
    public async Task RequestSnapshotsBorrowedStreamAndConvertsOnWorkerToFrozenBoundedPixels()
    {
        using var source = Png(1600, 800); source.Position = 7;
        var item = new ObservablePackImage(source, "Owned fixture");
        var request = (PreviewImageRequest)ObservablePackImageToBitmapConverter.AsyncInstance.Convert(
            new object[] { item, source }, typeof(object), null, CultureInfo.InvariantCulture);
        Assert.Equal(7, source.Position);
        source.Dispose(); // The editor may replace/remove its stream while conversion is queued.
        var image = Assert.IsAssignableFrom<BitmapSource>(await Task.Run(request.Load));
        Assert.True(image.IsFrozen); Assert.Equal(1024, image.PixelWidth); Assert.Equal(512, image.PixelHeight);
        Assert.Same(image, await Task.Run(request.Load));
    }

    private static MemoryStream Png(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 80; pixels[i + 3] = 255; }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        var stream = new MemoryStream(); encoder.Save(stream); stream.Position = 0; return stream;
    }
}
