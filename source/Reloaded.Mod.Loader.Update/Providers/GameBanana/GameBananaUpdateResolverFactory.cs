using IOEx = Reloaded.Mod.Loader.IO.Utility.IOEx;
using IPackageResolver = Sewer56.Update.Interfaces.IPackageResolver;

namespace Reloaded.Mod.Loader.Update.Providers.GameBanana;

/// <summary>
/// Allows for updating of packages sourced from GameBanana.
/// </summary>
public class GameBananaUpdateResolverFactory : IUpdateResolverFactory
{
    private static IPackageExtractor _extractor = new SevenZipSharpExtractor();

    /// <inheritdoc />
    public IPackageExtractor Extractor { get; } = _extractor;

    /// <inheritdoc />
    public string ResolverId { get; } = "GameBanana";

    /// <inheritdoc />
    public string FriendlyName { get; } = "GameBanana";

    /// <inheritdoc/>
    public void Migrate(PathTuple<ModConfig> mod, PathTuple<ModUserConfig>? userConfig)
    {
        MigrateFromLegacyModConfig(mod);
    }

    /// <inheritdoc/>
    public IPackageResolver? GetResolver(PathTuple<ModConfig> mod, PathTuple<ModUserConfig>? userConfig, UpdaterData data)
    {
        // The entry can be present but null ("GameBanana": null).
        if (!this.TryGetConfiguration<GameBananaConfig>(mod, out var gbConfig) || gbConfig == null)
            return null;

        return new GameBananaUpdateResolver(new GameBananaResolverConfiguration()
        {
            ItemId = (int) gbConfig!.ItemId,
            ModType = gbConfig.ItemType
        }, data.CommonPackageResolverSettings);
    }

    /// <inheritdoc />
    public bool TryGetConfigurationOrDefault(PathTuple<ModConfig> mod, out object configuration)
    {
        var result = this.TryGetConfiguration<GameBananaConfig>(mod, out var config);
        configuration = config ?? new GameBananaConfig();
        return result;
    }
    
    private void MigrateFromLegacyModConfig(PathTuple<ModConfig> mod)
    {
        // Performs migration from legacy separate file config to integrated config.
        var configPath = GameBananaConfig.GetFilePath(GetModDirectory(mod));
        if (File.Exists(configPath))
        {
            // If deleting the legacy file failed on an earlier run, the integrated config may
            // since have been changed; don't overwrite it again.
            // A null entry ("GameBanana": null) holds nothing to keep, so import the legacy file over it.
            if (this.TryGetConfiguration<GameBananaConfig>(mod, out var existing) && existing != null)
            {
                IOEx.TryDeleteFile(configPath);
                return;
            }

            var gbConfig = IConfig<GameBananaConfig>.FromPath(configPath);
            this.SetConfiguration(mod, gbConfig);
            mod.Save();
            IOEx.TryDeleteFile(configPath);
        }
    }

    private static string GetModDirectory(PathTuple<ModConfig> mod)
    {
        return Path.GetDirectoryName(mod.Path)!;
    }

    /// <summary>
    /// Stores a configuration describing how to update mod using GameBanana.
    /// </summary>
    [Equals(DoNotAddEqualityOperators = true)]
    public class GameBananaConfig : IConfig<GameBananaConfig>
    {
        private const string DefaultCategory = "GameBanana Settings";

        /// <summary/>
        public const string ConfigFileName = "ReloadedGamebananaUpdater.json";

        /// <summary/>
        public static string GetFilePath(string directoryFullPath) => $"{directoryFullPath}\\{ConfigFileName}";

        /// <summary>
        /// Type of the item on GameBanana, typically 'Mod'
        /// </summary>
        [Category(DefaultCategory)]
        [Description("Type of the item on GameBanana.\n" +
                     "Valid values: 'Mod', 'Sound', 'Wip'.\n" +
                     "#Must use exact same case!!")]
        public string ItemType { get; set; } = "Mod";

        /// <summary>
        /// Id of the item on GameBanana, this is the last number in the URL to your mod page.
        /// </summary>
        [Category(DefaultCategory)]
        [Description("Id of the item on GameBanana, this is the last number in the URL to your mod page.\n" +
                     "e.g. 150115 if your mod URL is https://gamebanana.com/mods/150115.\n" +
                     "To get the URL to your mod page, you might need to upload your mod first as private.")]
        public long ItemId { get; set; }

        // Reflection-less JSON
        /// <inheritdoc />
        public static JsonTypeInfo<GameBananaConfig> GetJsonTypeInfo(out bool supportsSerialize)
        {
            supportsSerialize = true;
            return GameBananaConfigContext.Default.GameBananaConfig;
        }
        
        /// <inheritdoc />
        public JsonTypeInfo<GameBananaConfig> GetJsonTypeInfoNet5(out bool supportsSerialize) => GetJsonTypeInfo(out supportsSerialize);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GameBananaUpdateResolverFactory.GameBananaConfig))]
internal partial class GameBananaConfigContext : JsonSerializerContext { }