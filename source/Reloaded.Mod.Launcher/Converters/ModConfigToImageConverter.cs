namespace Reloaded.Mod.Launcher.Converters;

public class ModConfigToImageConverter : IMultiValueConverter
{
    public static ModConfigToImageConverter Instance = new ModConfigToImageConverter();
    public static IMultiValueConverter AsyncInstance { get; } = new RequestConverter();

    private sealed class RequestConverter : IMultiValueConverter
    {
        public object Convert(object[] value, Type targetType, object parameter, CultureInfo culture) =>
            value[0] is PathTuple<ModConfig> config
                ? new PreviewImageRequest(() => Instance.GetImageForModConfig(config,
                    parameter is string text && int.TryParse(text, out var edge) && edge > 0 ? edge : 512)) : null!;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    /// <inheritdoc />
    public object Convert(object[] value, Type targetType, object parameter, CultureInfo culture)
    {
        // value[0]: The path & config tuple.
        // value[1]: The icon path property. (config.Config.ModIcon). This is so we can receive property changed events.
        if (value[0] is PathTuple<ModConfig> config)
        {
            var edge = parameter is string text && int.TryParse(text, out var requested) && requested > 0 ? requested : 512;
            return GetImageForModConfig(config, edge);
        }

        return null!;
    }

    /// <inheritdoc />
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Obtains an image to represent a given mod, either a custom one or the default placeholder.
    /// </summary>
    public ImageSource GetImageForModConfig(PathTuple<ModConfig> modConfig)
        => GetImageForModConfig(modConfig, 512);

    private ImageSource GetImageForModConfig(PathTuple<ModConfig> modConfig, int edge)
    {
        var uri = modConfig.Config.TryGetIconPath(modConfig.Path, out string iconPath) ? new Uri(iconPath, UriKind.RelativeOrAbsolute) : WpfConstants.PlaceholderImagePath;
        return Imaging.BitmapFromUri(uri, edge);
    }
}
