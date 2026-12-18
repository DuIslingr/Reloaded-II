using Environment = System.Environment;

namespace Reloaded.Mod.Loader.Utilities.Steam;

[ExcludeFromCodeCoverage(Justification = "Requires Steam API. Not Testable.")]
public class SteamHook
{
    /* Constants */
    public const string SteamAPI32 = "steam_api.dll";
    public const string SteamAPI64 = "steam_api64.dll";

    public const string RestartAppIfNecessaryName = "SteamAPI_RestartAppIfNecessary";
    public const string IsSteamRunningName        = "SteamAPI_IsSteamRunning";

    /* Hook */
    private IHook<RestartAppIfNecessary> _restartAppIfNecessaryHook;  // Newer games
    private IHook<IsSteamRunning> _isSteamRunningHook;                // Older games
    private string _applicationFolder;
    private readonly SteamAppIdLookup _appIdLookup;
    private readonly Logger _logger;

    /* Setup */
    public SteamHook(IReloadedHooks hooks, Logger logger, string applicationFolder)
    {
        _applicationFolder = applicationFolder;
        _logger = logger;
        _appIdLookup = new SteamAppIdLookup(applicationFolder, Environment.GetEnvironmentVariable("SteamAppId"));
        var steamApiPath = Path.Combine(applicationFolder, Environment.Is64BitProcess ? SteamAPI64 : SteamAPI32);
        if (!File.Exists(steamApiPath) && !TryFindUnrealSteamApi(out steamApiPath))
            return;

        // Hook relevant functions
        var libraryAddress = Native.Kernel32.LoadLibraryW(steamApiPath);
        // Assign each hook before activating it: the handlers call OriginalFunction through these fields,
        // and the game can call the export as soon as the hook is active.
        _restartAppIfNecessaryHook = HookExportedFunction<RestartAppIfNecessary>(libraryAddress, RestartAppIfNecessaryName, RestartAppIfNecessaryImpl);
        _restartAppIfNecessaryHook?.Activate();
        _isSteamRunningHook = HookExportedFunction<IsSteamRunning>(libraryAddress, IsSteamRunningName, IsSteamRunningImpl);
        _isSteamRunningHook?.Activate();

        // Drop steam_appid.txt
        DropSteamAppId(logger);

        // Local function.
        IHook<T> HookExportedFunction<T>(IntPtr libraryHandle, string functionName, T handler)
        {
            var functionPtr = Native.Kernel32.GetProcAddress(libraryHandle, functionName);
            if (functionPtr == IntPtr.Zero)
            {
                logger.SteamWriteLineAsync($"{functionName} not found.", logger.ColorWarning);
                return null;
            }

            logger.SteamWriteLineAsync($"{functionName} hooked successfully.", logger.ColorSuccess);
            return hooks.CreateHook<T>(handler, (long)functionPtr);
        }
    }

    // This is a hack and only applies to UE4 games (leaving as is until R3)
    private bool TryFindUnrealSteamApi(out string steamApiPath)
    {
        steamApiPath = null;
        
        // Assuming consistent folder structure is used for Unreal Engine games
        var steamWorksPath = Path.Combine(_applicationFolder, @"..\..\..\Engine\Binaries\ThirdParty\SteamWorks");
        if (!Directory.Exists(steamWorksPath))
            return false;
        
        // Only the DLL matching this process: steam_api??.dll missed the 32-bit steam_api.dll and could pick a 64-bit DLL in a 32-bit game.
        var fileName = Environment.Is64BitProcess ? SteamAPI64 : SteamAPI32;
        steamApiPath = Directory.EnumerateFiles(steamWorksPath, fileName, SearchOption.AllDirectories).FirstOrDefault();
        return steamApiPath != null;
    }

    private void DropSteamAppId(Logger logger)
    {
        try
        {
            var appId = _appIdLookup.Find();
            if (appId.HasValue)
            {
                logger.SteamWriteLineAsync($"Found Steam Library Entry with Id {appId.Value}. Dropping {SteamAppId.FileName}.", logger.ColorSuccess);
                SteamAppId.WriteToDirectory(_applicationFolder, appId.Value);
                return;
            }

            logger.SteamWriteLineAsync($"Application not found in any Steam library. Recommend dropping a {SteamAppId.FileName} yourself.", logger.ColorError);
        }
        catch (Exception e)
        {
            logger.SteamWriteLineAsync($"Failed to scan through Steam games and locate current game. Error: {e.Message}, {e.StackTrace}", logger.ColorError);
        }
    }

    private bool IsSteamRunningImpl()
    {
        _isSteamRunningHook.OriginalFunction();
        return true;
    }

    private bool RestartAppIfNecessaryImpl(uint appid)
    {
        // Called from native code: an exception here would skip the original function and unwind
        // through the game's frames, so app ID preparation is best effort.
        try
        {
            //Check if API passes 0 for appid and obtain the ID from SteamAppsManager.
            if (appid == 0)
            {
                var resolved = _appIdLookup.Find();
                if (resolved.HasValue) appid = (uint)resolved.Value;
            }

            // Write the Steam AppID to a local file when correct ID is obtained, and proceed with the original function call.
            if (appid != 0)
            {
                SteamAppId.WriteToDirectory(_applicationFolder, (int)appid);
            }
        }
        catch (Exception e)
        {
            _logger.SteamWriteLineAsync($"Failed to prepare {SteamAppId.FileName}: {e.Message}", _logger.ColorError);
        }

        _restartAppIfNecessaryHook.OriginalFunction(appid);
        return false;
    }

    /*
        See: https://partner.steamgames.com/doc/api/steam_api#SteamAPI_RestartAppIfNecessary
    */

    [Hooks.Definitions.X64.Function(Hooks.Definitions.X64.CallingConventions.Microsoft)]
    [Hooks.Definitions.X86.Function(Hooks.Definitions.X86.CallingConventions.Cdecl)]
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool RestartAppIfNecessary(uint appId);

    [Hooks.Definitions.X64.Function(Hooks.Definitions.X64.CallingConventions.Microsoft)]
    [Hooks.Definitions.X86.Function(Hooks.Definitions.X86.CallingConventions.Cdecl)]
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate bool IsSteamRunning();
}
