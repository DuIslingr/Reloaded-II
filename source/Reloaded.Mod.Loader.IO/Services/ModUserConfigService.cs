namespace Reloaded.Mod.Loader.IO.Services;

/// <summary>
/// Service which provides access to various mod configurations.
/// </summary>
public class ModUserConfigService : ConfigServiceBase<ModUserConfig>
{
    /// <summary>
    /// All mod user configs by their unique ID.
    /// </summary>
    public Dictionary<string, PathTuple<ModUserConfig>> ItemsById { get; private set; } = new Dictionary<string, PathTuple<ModUserConfig>>(StringComparer.OrdinalIgnoreCase);

    private ModConfigService _modConfigService;

    /// <summary>
    /// Creates the service instance given an instance of the configuration.
    /// </summary>
    /// <param name="config">Mod loader config.</param>
    /// <param name="context">Context to which background events should be synchronized.</param>
    /// <param name="modConfigService">Allows to receive notifications on mods being deleted/created.</param>
    public ModUserConfigService(LoaderConfig config, ModConfigService modConfigService, SynchronizationContext context = null)
    {
        Initialize(config.GetModUserConfigDirectory(), ModUserConfig.ConfigFileName, GetAllConfigs, context, true);

        _modConfigService = modConfigService;
        try
        {
            modConfigService.OnAddItem += CreateUserConfigOnNewConfigCreated;
            CreateConfigsForModsWithoutAny();
        }
        catch { Dispose(); throw; }
    }

    protected override void OnSnapshotApplied(IReadOnlyList<PathTuple<ModUserConfig>> items)
    {
        ItemsById.Clear();
        foreach (var item in items) ItemsById[item.Config.ModId] = item;
    }

    protected override string GetConfigError(ModUserConfig config) => config.ModId == null ? "The user config has no ModId." : null;

    public override void Dispose()
    {
        if (_modConfigService != null) _modConfigService.OnAddItem -= CreateUserConfigOnNewConfigCreated;
        base.Dispose();
    }

    private void CreateConfigsForModsWithoutAny()
    {
        var knownIds = GetSnapshot().Select(x => x.Config.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var created = false;
        foreach (var mod in _modConfigService.GetSnapshot())
        {
            if (knownIds.Contains(mod.Config.ModId) || !TryGetUserConfigPath(mod.Config.ModId, out var filePath) || File.Exists(filePath)) continue;
            CreateUserConfigOnNewConfigCreated(mod);
            created = true;
        }
        // Constructors return a complete initial catalog, without relying on eventual watcher delivery.
        if (created) ForceRefresh();
    }

    private List<PathTuple<ModUserConfig>> GetAllConfigs() => ModUserConfig.GetAllUserConfigs(base.ConfigDirectory);

    // Report a failed save instead of throwing, so it doesn't stop the remaining mods (or a mod install) from being handled.
    // The file is created again the next time the service starts.
    private void CreateUserConfigOnNewConfigCreated(PathTuple<ModConfig> mod)
    {
        try { CreateUserConfig(mod); }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            ConfigReadDiagnostics.Report(ConfigDirectory, error);
        }
    }

    private void CreateUserConfig(PathTuple<ModConfig> tuple)
    {
        if (TryGetUserConfigPath(tuple.Config.ModId, out var filePath) && !File.Exists(filePath))
            IConfig<ModUserConfig>.ToPath(new ModUserConfig() { ModId = tuple.Config.ModId }, filePath);
    }

    // Mods whose ID can't be a folder name (e.g. empty or "..") get no user config, rather than one outside ConfigDirectory.
    private bool TryGetUserConfigPath(string modId, out string filePath)
    {
        filePath = null;
        if (!IOEx.TryGetChildFolderPath(ConfigDirectory, modId, out var folder))
            return false;

        filePath = Path.Combine(folder, ModUserConfig.ConfigFileName);
        return true;
    }
}