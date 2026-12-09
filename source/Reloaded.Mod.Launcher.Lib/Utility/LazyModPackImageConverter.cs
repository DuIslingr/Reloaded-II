namespace Reloaded.Mod.Launcher.Lib.Utility;

internal sealed class LazyModPackImageConverter : IModPackImageConverter
{
    private readonly Lazy<IModPackImageConverter> _converter;
    public LazyModPackImageConverter(Func<IModPackImageConverter> factory) => _converter = new(factory);
    public MemoryStream Convert(Span<byte> source, string originalExtension, out string newExtension) =>
        _converter.Value.Convert(source, originalExtension, out newExtension);
}
