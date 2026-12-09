using Imaging = System.Windows.Interop.Imaging;

namespace Reloaded.Mod.Launcher.Converters;

public class ApplicationPathTupleToImageConverter : IMultiValueConverter
{
    public static ApplicationPathTupleToImageConverter Instance = new ApplicationPathTupleToImageConverter();
    public static IMultiValueConverter AsyncInstance { get; } = new RequestConverter();

    private sealed class RequestConverter : IMultiValueConverter
    {
        public object Convert(object[] value, Type targetType, object parameter, CultureInfo culture) =>
            value[0] is PathTuple<ApplicationConfig> config ? new PreviewImageRequest(() => Instance.GetImageForAppConfig(config)) : null!;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <inheritdoc />
    public object Convert(object[] value, Type targetType, object parameter, CultureInfo culture)
    {
        // value[0]: The path & config tuple.
        // value[1]: The icon path property. (config.Config.AppIcon). This is so we can receive property changed events.
        if (value[0] is PathTuple<ApplicationConfig> config)
            return GetImageForAppConfig(config);

        return null!;
    }

    /// <inheritdoc />
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Obtains an image to represent a given application.
    /// The image is either a custom one or the icon of the application.
    /// </summary>
    private ImageSource GetImageForAppConfig(PathTuple<ApplicationConfig> applicationConfig)
    {
        // Check if custom icon exists.
        if (!string.IsNullOrEmpty(applicationConfig.Config.AppIcon))
        {
            if (ApplicationConfig.TryGetApplicationIcon(applicationConfig.Path, applicationConfig.Config, out var applicationIcon))
                return Misc.Imaging.BitmapFromUri(new Uri(applicationIcon, UriKind.Absolute), 512);
        }

        // Otherwise extract new icon from executable.
        var appLocation = ApplicationConfig.GetAbsoluteAppLocation(applicationConfig);
        if (File.Exists(appLocation))
        {
            // Else make new from icon.
            return PreviewImageCache.Shared.GetFileIcon(appLocation, () =>
            {
                using Icon? ico = Icon.ExtractAssociatedIcon(appLocation);
                if (ico == null) return Misc.Imaging.GetPlaceholderIcon();
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze(); return bitmap;
            });
        }

        return Misc.Imaging.GetPlaceholderIcon();
    }
}
