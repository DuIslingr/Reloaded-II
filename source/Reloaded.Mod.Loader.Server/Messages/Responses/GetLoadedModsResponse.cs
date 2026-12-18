namespace Reloaded.Mod.Loader.Server.Messages.Responses;

/// <summary>
/// Response that returns the list of currently loaded in mods.
/// </summary>
public struct GetLoadedModsResponse : IMessage<GetLoadedModsResponse, MessagePackSerializer<GetLoadedModsResponse>, BrotliCompressor>, IKeyedMessage
{
    public sbyte GetMessageType() => (sbyte)MessageType.GetLoadedMods;
    public MessagePackSerializer<GetLoadedModsResponse> GetSerializer() => new();
    public BrotliCompressor GetCompressor() => new();

    /// <summary>
    /// List of currently loaded mod instances.
    /// </summary>
    public ServerModInfo[] Mods { get; set; }

    /// <inheritdoc/>
    public MessageKey Key { get; set; }

    /// <summary>
    /// Returns a list of loaded mods.
    /// </summary>
    /// <param name="mods">The list of loaded-in mods.</param>
    /// <param name="key">Individual key associated with the original message.</param>
    public GetLoadedModsResponse(ModInfo[] mods, MessageKey key = default)
    {
        Mods = GC.AllocateUninitializedArray<ServerModInfo>(mods.Length);
        for (int x = 0; x < Mods.Length; x++)
            Mods[x] = ToServerModInfo(mods[x]);

        Key = key;
    }

    /// <summary>
    /// Copies a loaded mod's details into the type sent to clients.
    /// </summary>
    private static ServerModInfo ToServerModInfo(ModInfo mod) => new(mod.State, ToServerModConfig(mod.Config), mod.CanSuspend, mod.CanUnload);

    private static ModConfig ToServerModConfig(IModConfig config) => new()
    {
        ModId = config.ModId,
        ModName = config.ModName,
        ModAuthor = config.ModAuthor,
        ModVersion = config.ModVersion,
        ModDescription = config.ModDescription,
        ModDll = config.ModDll,
        ModIcon = config.ModIcon,
        ModR2RManagedDll32 = config.ModR2RManagedDll32,
        ModR2RManagedDll64 = config.ModR2RManagedDll64,
        ModNativeDll32 = config.ModNativeDll32,
        ModNativeDll64 = config.ModNativeDll64,
        IsLibrary = config.IsLibrary,
        ReleaseMetadataFileName = config.ReleaseMetadataFileName,
        PluginData = config.PluginData == null ? null : new Dictionary<string, object>(config.PluginData),
        IsUniversalMod = config.IsUniversalMod,
        ModDependencies = CopyArray(config.ModDependencies),
        OptionalDependencies = CopyArray(config.OptionalDependencies),
        SupportedAppId = CopyArray(config.SupportedAppId),
    };

    private static string[] CopyArray(string[] array) => array == null ? null! : (string[])array.Clone();

    /// <summary>
    /// For serialization.
    /// </summary>
    public GetLoadedModsResponse() 
    {
        Mods = Array.Empty<ServerModInfo>();
        Key = new MessageKey();
    }
}