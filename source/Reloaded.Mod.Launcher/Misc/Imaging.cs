using Reloaded.Memory.Extensions;
using Image = System.Drawing.Image;
using Rectangle = System.Drawing.Rectangle;

namespace Reloaded.Mod.Launcher.Misc;

public class Imaging
{
    private static BitmapImage? _placeholderIcon;

    /// <summary>
    /// Converts a WPF URI into a image.
    /// </summary>
    public static BitmapImage BitmapFromUri(Uri source)
    {
        string uri = source.OriginalString.Replace("pack://siteoforigin:,,,", Constants.ApplicationDirectory);
        using var stream = new FileStream(uri, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bitmapImage = BitmapFromStream(stream);
        return bitmapImage;
    }

    /// <summary>Loads a bounded, cached preview while retaining the full-size compatibility overload.</summary>
    public static BitmapSource BitmapFromUri(Uri source, int maximumEdge)
    {
        string path = source.OriginalString.Replace("pack://siteoforigin:,,,", Constants.ApplicationDirectory);
        try { return PreviewImageCache.Shared.GetFile(path, maximumEdge); }
        catch (Exception) { return GetPlaceholderIcon(); }
    }

    /// <summary>
    /// Loads an image from a given stream.
    /// </summary>
    public static BitmapImage BitmapFromStreamViaPhotoSauce(Stream stream, int? decodePixelWidth = null, int? decodePixelHeight = null)
    {
        var origPosition = stream.Position;
        try
        {
            var data = GC.AllocateUninitializedArray<byte>((int)stream.Length);
            stream.CopyTo(new MemoryStream(data));
            var memStream = BmpImageConverter.Instance.Convert(data, "", out _);
            return BitmapFromStream(memStream, decodePixelWidth, decodePixelHeight);
        }
        finally
        {
            stream.Position = origPosition;
        }
    }

    internal static BitmapSource PackPreview(byte[] data, int edge) =>
        PreviewImageCache.Shared.GetBytes(new Uri("urn:reloaded:pack-preview"), data, edge, () =>
        {
            using var converted = BmpImageConverter.Instance.Convert(data, "", out _);
            var bounded = PreviewImageCache.Decode(converted, edge);
            // Detach from the full-size converted BMP stream before caching the preview.
            var stride = (bounded.PixelWidth * bounded.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[stride * bounded.PixelHeight]; bounded.CopyPixels(pixels, stride, 0);
            var result = BitmapSource.Create(bounded.PixelWidth, bounded.PixelHeight, bounded.DpiX, bounded.DpiY,
                bounded.Format, bounded.Palette, pixels, stride);
            result.Freeze(); return result;
        });

    internal static BitmapImage PackPreviewBitmap(byte[] data, int edge) =>
        (BitmapImage)PreviewImageCache.Shared.GetBytes(new Uri("urn:reloaded:pack-preview-bitmap"), data, edge, () =>
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(PackPreview(data, edge)));
            using var stream = new MemoryStream(); encoder.Save(stream); stream.Position = 0;
            return BitmapFromStream(stream);
        });

    /// <summary>
    /// Loads an image from a given stream.
    /// </summary>
    public static BitmapImage BitmapFromStream(Stream stream, int? decodePixelWidth = null, int? decodePixelHeight = null)
    {
        var bitmapImage = new BitmapImage();
        bitmapImage.BeginInit();
        bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
        bitmapImage.StreamSource = stream;
        
        if (decodePixelHeight.HasValue)
            bitmapImage.DecodePixelHeight = decodePixelHeight.Value;

        if (decodePixelWidth.HasValue)
            bitmapImage.DecodePixelWidth = decodePixelWidth.Value;

        bitmapImage.EndInit();
        bitmapImage.Freeze();
        return bitmapImage;
    }

    /// <summary>
    /// Gets the icon used for placeholders in Reloaded.
    /// </summary>
    public static BitmapImage GetPlaceholderIcon()
    {
        if (_placeholderIcon != null)
            return _placeholderIcon;

        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.UriSource = new Uri(Paths.PLACEHOLDER_IMAGE, UriKind.RelativeOrAbsolute);
        img.EndInit();
        img.Freeze();
        img.Freeze();

        _placeholderIcon = img;
        return img;
    }

    public static Image ImageFromUri(Uri source)
    {
        string uri = source.OriginalString.Replace("pack://siteoforigin:,,,", Constants.ApplicationDirectory);
        using var stream = new FileStream(uri, FileMode.Open, FileAccess.Read, FileShare.Read);
        // GDI+ reads from the stream for the image's lifetime; copy it before the stream is closed.
        using var image = Image.FromStream(stream);
        return new System.Drawing.Bitmap(image);
    }

    /*
     * Inspired by: https://gist.github.com/darkfall/1656050
     * Originally licensed with CC-BY-SA.
     */

    /// <summary>
    /// Converts a PNG image to a icon (ico) with all supported Windows sizes.
    /// </summary>
    /// <param name="inputBitmap">The input image.</param>
    /// <param name="output">The output stream.</param>
    public unsafe static bool TryConvertToIcon(Bitmap inputBitmap, Stream output)
    {
        if (inputBitmap == null)
            return false;

        int[] sizes = { 256, 64, 48, 32, 16 };

        // Generate PNGs for all sizes and toss them in streams
        var streams = new List<MemoryStream>();
        foreach (int size in sizes)
        {
            var newBitmap = ResizeImage(inputBitmap, size, size);
            if (newBitmap == null)
                return false;

            var imageStream = new MemoryStream();
            newBitmap.Save(imageStream, ImageFormat.Png);
            streams.Add(imageStream);
        }

        using var iconWriter = new MemoryStream();
            
        // Write ICO header.
        iconWriter.Write(new IcoHeader()
        {
            ImageType = 1,
            NumberOfImages = (short) sizes.Length
        });

        // Make Image Headers
        var imageDataOffset = sizeof(IcoHeader) + (sizeof(IcoEntry) * sizes.Length);
        for (int x = 0; x < sizes.Length; x++)
        {
            iconWriter.Write(new IcoEntry()
            {
                Width = (byte) sizes[x],
                Height = (byte) sizes[x],
                BitsPerPixel = 32,
                SizeOfImageData = (int)streams[x].Length,
                OffsetOfImageData = imageDataOffset
            });

            imageDataOffset += (int)streams[x].Length;
        }

        // Write Image Data
        for (int i = 0; i < sizes.Length; i++)
        {
            iconWriter.Write(streams[i].ToArray());
            streams[i].Close();
        }

        iconWriter.Flush();
        output.Write(iconWriter.ToArray());
        return true;
    }

    /// <summary>
    /// Converts a PNG image to a icon (ico)
    /// </summary>
    /// <param name="input">The input stream</param>
    /// <param name="output">The output stream</param
    public static bool TryConvertToIcon(Stream input, Stream output)
    {
        var inputBitmap = (Bitmap) Image.FromStream(input);
        return TryConvertToIcon(inputBitmap, output);
    }

    /// <summary>
    /// Converts a PNG image to a icon (ico)
    /// </summary>
    /// <param name="inputPath">The input path.</param>
    /// <param name="outputPath">The output path.</param>
    public static bool TryConvertToIcon(string inputPath, string outputPath)
    {
        using FileStream inputStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using FileStream outputStream = new FileStream(outputPath, FileMode.OpenOrCreate);
        return TryConvertToIcon(inputStream, outputStream);
    }

    /// <summary>
    /// Converts an image to a icon (ico)
    /// </summary>
    /// <param name="inputImage">The input image.</param>
    /// <param name="outputPath">The output path.</param>
    public static bool TryConvertToIcon(Image inputImage, string outputPath)
    {
        using FileStream outputStream = new FileStream(outputPath, FileMode.OpenOrCreate);
        return TryConvertToIcon(new Bitmap(inputImage), outputStream);
    }


    /// <summary>
    /// Resize the image to the specified width and height.
    /// Found on stackoverflow: https://stackoverflow.com/questions/1922040/resize-an-image-c-sharp
    /// </summary>
    /// <param name="image">The image to resize.</param>
    /// <param name="width">The width to resize to.</param>
    /// <param name="height">The height to resize to.</param>
    public static Bitmap ResizeImage(Image image, int width, int height)
    {
        var destRect = new Rectangle(0, 0, width, height);
        var destImage = new Bitmap(width, height);

        destImage.SetResolution(image.HorizontalResolution, image.VerticalResolution);

        using var graphics = Graphics.FromImage(destImage);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.SmoothingMode = SmoothingMode.HighQuality;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        using var wrapMode = new ImageAttributes();
        wrapMode.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(image, destRect, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, wrapMode);

        return destImage;
    }

#pragma warning disable 0649
    internal struct IcoHeader
    {
        public short Reserved;
        public short ImageType;
        public short NumberOfImages;
    }

    internal struct IcoEntry
    {
        public byte Width;
        public byte Height;
        public byte NumColors;
        public byte Reserved;
        public short ColorPlanes;
        public short BitsPerPixel;
        public int SizeOfImageData;
        public int OffsetOfImageData;
    }
#pragma warning restore 0649
}
