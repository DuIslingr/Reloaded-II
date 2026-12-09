
using Reloaded.Mod.Loader.Update.Packs;
using Button = Sewer56.UI.Controller.Core.Enums.Button;
using Image = System.Windows.Controls.Image;

namespace Reloaded.Mod.Launcher.Utility;

/// <summary>
/// Extensions for various HandyControl methods.
/// </summary>
public static class HandyControlExtensions
{
    /// <summary>
    /// Handles inputs for scrolling the carousel on controller.
    /// </summary>
    /// <param name="carousel">The carousel to scroll the image.</param>
    /// <param name="state">The current control state.</param>
    /// <param name="handled">Whether the controls were handled.</param>
    public static void HandleCarouselImageScrollOnController(this Carousel carousel, in ControllerState state, ref bool handled)
    {
        if (state.IsButtonPressed(Button.Decrement))
        {
            handled = true;
            carousel.PageIndex -= 1;
            return;
        }

        if (state.IsButtonPressed(Button.Increment))
        {
            handled = true;
            carousel.PageIndex += 1;
            return;
        }
    }

    /// <summary>
    /// Downloads an image from a given URI and adds it to the carousel
    /// </summary>
    /// <param name="carousel">The carousel to add image to.</param>
    /// <param name="uri">Uri to download images from.</param>
    /// <param name="cacheService">Service used to download and/or get cached images.</param>
    public static Task AddImageFromUri(this Carousel carousel, Uri uri, ImageCacheService cacheService)
        => AddImageFromUri(carousel, uri, cacheService, CancellationToken.None);

    /// <summary>Loads a preview while its owning page remains active.</summary>
    public static async Task AddImageFromUri(this Carousel carousel, Uri uri, ImageCacheService cacheService, CancellationToken token)
    {
        // We're using ConfigureAwait(false) to allow other threads to pick this up.
        // Helps prevent potential stutters when converting image.
        try
        {
            token.ThrowIfCancellationRequested();
            var data = await cacheService.GetOrDownloadFileFromUrl(uri, cacheService.DefaultExpiration, token: token).ConfigureAwait(false);
            // A warm byte-cache hit can complete synchronously; explicitly keep decode off the UI.
            var image = await Task.Run(() => PreviewImageCache.Shared.GetBytes(uri, data, 1024), token).ConfigureAwait(false);
            await ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(() =>
            {
                if (!token.IsCancellationRequested) AddImageCore(carousel, image);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (token.IsCancellationRequested) return;
            // Load default image just in case.
            await ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(() =>
            {
                if (!token.IsCancellationRequested) AddImageCore(carousel, Imaging.GetPlaceholderIcon());
            }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Adds an image to the carousel based on bitmap.
    /// </summary>
    /// <param name="carousel">The carousel to add image to.</param>
    /// <param name="bitmap">The image to apply to the bitmap.</param>
    public static void AddImageFromBitmap(this Carousel carousel, BitmapImage bitmap)
        => AddImageFromBitmap(carousel, (BitmapSource)bitmap);

    /// <summary>Adds an already frozen decoded preview.</summary>
    public static void AddImageFromBitmap(this Carousel carousel, BitmapSource bitmap)
        => ActionWrappers.ExecuteWithApplicationDispatcherAsync(() => AddImageCore(carousel, bitmap));

    private static void AddImageCore(Carousel carousel, BitmapSource bitmap)
    {
        var image = new Image { Source = bitmap, Height = carousel.Height, Width = carousel.Width };
        carousel.Items.Add(image); carousel.UpdatePageButtons();
    }

    /// <summary>
    /// Adds a captioned item to the carousel.
    /// Carousel must use custom ItemTemplate that supports this.
    /// </summary>
    /// <param name="carousel">The carousel to add image to.</param>
    /// <param name="bitmap">The image to apply to the bitmap.</param>
    /// <param name="caption">The caption to apply to the image.</param>
    public static void AddCaptionedCarouselImage(this Carousel carousel, BitmapImage bitmap, string? caption)
    {
        ActionWrappers.ExecuteWithApplicationDispatcherAsync(() =>
        {
            carousel.Items.Add(new CaptionedCarouselItem()
            {
                BitmapImage = bitmap,
                Caption = caption
            });
            carousel.UpdatePageButtons();
        });
    }

    /// <summary>
    /// Adds images with captions to the carousel.
    /// </summary>
    /// <param name="carousel">The carousel to receive the images.</param>
    /// <param name="images">The images to add to the carousel.</param>
    /// <param name="reader">The reader from which images are to be obtained..</param>
    public static async Task AddCaptionedImages(this Carousel carousel, List<ReloadedPackImage> images, ReloadedPackReader reader)
    {
        if (images is not { Count: > 0 })
        {
            carousel.Visibility = Visibility.Collapsed;
            return;
        }

        for (int x = 0; x < images.Count; x++)
        {
            var result = await Task.Run(() =>
            {
                return Imaging.PackPreviewBitmap(reader.GetImage(images[x].Path), 1024);
            });

            carousel.AddCaptionedCarouselImage(result, images[x].Caption);
        }
    }

    /// <summary>
    /// Force changes the index of the carousel to make it scroll.
    /// This works around a carousel bug.
    /// </summary>
    public static async Task ForceUpdateCarouselIndex(this Carousel carousel, int index, int delayMs = 333)
    {
        // TODO: Probably fix the carousel item itself.
        await Task.Delay(delayMs);
        if (index == carousel.PageIndex)
            carousel.PageIndex = -1;

        carousel.PageIndex = index;
    }
}

/// <summary>
/// Represents a HandyControl carousel item with a specific caption.
/// </summary>
public class CaptionedCarouselItem
{
    public BitmapImage BitmapImage { get; set; } = null!;
    public string? Caption { get; set; }
}
