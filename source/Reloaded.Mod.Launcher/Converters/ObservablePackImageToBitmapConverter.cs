namespace Reloaded.Mod.Launcher.Converters;

public class ObservablePackImageToBitmapConverter : IValueConverter
{
    public static ObservablePackImageToBitmapConverter Instance { get; set; } = new();
    public static IMultiValueConverter AsyncInstance { get; } = new RequestConverter();

    private sealed class RequestConverter : IMultiValueConverter
    {
        public object Convert(object[] value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value[0] is not ObservablePackImage item) return null!;
            var data = item.ToArray(); // Snapshot the borrowed stream before the editor can replace it.
            return new PreviewImageRequest(() => Imaging.PackPreview(data, 1024));
        }
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var item = (ObservablePackImage)value;
        // This is not a bug/oversight. Photosauce doesn't run from STA threads.
        return Task.Run(() => Imaging.BitmapFromStreamViaPhotoSauce(item.Image)).Result; 
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
