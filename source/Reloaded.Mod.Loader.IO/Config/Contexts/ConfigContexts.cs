namespace Reloaded.Mod.Loader.IO.Config.Contexts;

[JsonSourceGenerationOptions(WriteIndented = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(LoaderConfig))]
internal partial class LoaderConfigContext : JsonSerializerContext
{
    internal static JsonTypeInfo<LoaderConfig> SerializationInfo => SerializationCache.Info;
    private static class SerializationCache
    {
        internal static readonly JsonTypeInfo<LoaderConfig> Info = ConfigSerialization.Create<LoaderConfig>(Default);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ApplicationConfig))]
internal partial class ApplicationConfigContext : JsonSerializerContext
{
    internal static JsonTypeInfo<ApplicationConfig> SerializationInfo => SerializationCache.Info;
    private static class SerializationCache
    {
        internal static readonly JsonTypeInfo<ApplicationConfig> Info = ConfigSerialization.Create<ApplicationConfig>(Default);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ModConfig))]
internal partial class ModConfigContext : JsonSerializerContext
{
    internal static JsonTypeInfo<ModConfig> SerializationInfo => SerializationCache.Info;
    private static class SerializationCache
    {
        internal static readonly JsonTypeInfo<ModConfig> Info = ConfigSerialization.Create<ModConfig>(Default);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ModSet))]
internal partial class ModSetContext : JsonSerializerContext { }

[JsonSourceGenerationOptions(WriteIndented = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ModUserConfig))]
internal partial class ModUserConfigContext : JsonSerializerContext
{
    internal static JsonTypeInfo<ModUserConfig> SerializationInfo => SerializationCache.Info;
    private static class SerializationCache
    {
        internal static readonly JsonTypeInfo<ModUserConfig> Info = ConfigSerialization.Create<ModUserConfig>(Default);
    }
}

internal static class ConfigSerialization
{
    internal static JsonTypeInfo<T> Create<T>(JsonSerializerContext generated)
    {
        // Use generated metadata for known config types, preserving arbitrary runtime PluginData values.
        var options = new JsonSerializerOptions(generated.Options)
        {
            TypeInfoResolver = JsonTypeInfoResolver.Combine(generated, new DefaultJsonTypeInfoResolver())
        };
        return (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
    }
}
