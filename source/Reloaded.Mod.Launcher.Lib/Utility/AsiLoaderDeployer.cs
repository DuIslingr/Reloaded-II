using FileMode = System.IO.FileMode;

namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>
/// Utility class that simplifies the deployment of Ultimate ASI Loader to a given application.
/// </summary>
public class AsiLoaderDeployer
{
    /// <summary>
    /// The application for which the ASI Loader will be deployed.
    /// </summary>
    public PathTuple<ApplicationConfig> Application { get; }

    /// <summary>
    /// Deploys Ultimate ASI Loader to a given application profile.
    /// </summary>
    public AsiLoaderDeployer(PathTuple<ApplicationConfig> application)
    {
        Application = application;
    }

    /// <summary>
    /// True if executable is 64bit, else false.
    /// </summary>
    /// <param name="filePath">Path of the EXE file.</param>
    public bool Is64Bit(string filePath)
    {
        using var parser = new BasicPeParser(filePath);
        return !parser.Is32BitHeader;
    }

    /// <summary>
    /// Checks if the ASI loader can be deployed.
    /// </summary>
    public bool CanDeploy()
    {
        var appLocation = ApplicationConfig.GetAbsoluteAppLocation(Application);
        if (!File.Exists(appLocation))
            return false;

        try
        {
            using var peParser = new BasicPeParser(appLocation);
            return GetSupportedDllFromParser(peParser);
        }
        catch (Exception e)
        {
            Errors.HandleException(e, Resources.ErrorCantReadExeFileAsiLoaderDeploy.Get());
            return false;
        }
    }

    private bool GetSupportedDllFromParser(BasicPeParser peParser)
    {
        try
        {
            return GetFirstSupportedDllFile(peParser) != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Deploys the ASI loader (if needed) and bootstrapper to the game folder.
    /// </summary>
    public void DeployAsiLoader(out string? asiLoaderPath, out string bootstrapperPath)
    {
        asiLoaderPath = null;
        bootstrapperPath = GetBootstrapperInstallPath(out bool alreadyHasAsiPlugins);

        // The loader goes in before the bootstrapper: an .asi in the game folder is what makes later runs
        // assume the loader is installed, so a failed loader install must not leave the bootstrapper behind.
        string? backupPath = null;
        var loaderWritten = false;
        try
        {
            if (!alreadyHasAsiPlugins)
            {
                var appLocation = ApplicationConfig.GetAbsoluteAppLocation(Application);
                using var peParser = new BasicPeParser(appLocation);
                var appDirectory = Path.GetDirectoryName(appLocation)!;
                var supportedDlls = peParser.Is32BitHeader ? AsiLoaderSupportedDll32 : AsiLoaderSupportedDll64;
                var dllName = ChooseLoaderDllName(peParser.GetImportDescriptorNames(), supportedDlls,
                    name => File.Exists(Path.Combine(appDirectory, name)));
                asiLoaderPath = Path.Combine(appDirectory, dllName!);

                // Every usable name is taken (e.g. by another tool's proxy DLL); keep that file instead of losing it.
                if (File.Exists(asiLoaderPath))
                {
                    backupPath = GetFreeBackupPath(asiLoaderPath, File.Exists);
                    File.Move(asiLoaderPath, backupPath);
                }

                ExtractAsiLoader(asiLoaderPath, !peParser.Is32BitHeader);
                loaderWritten = true;
            }

            DeployBootstrapper(bootstrapperPath);
        }
        catch
        {
            var loaderPath = asiLoaderPath;
            if (loaderWritten)
                ActionWrappers.TryCatchDiscard(() => File.Delete(loaderPath!));
            if (backupPath != null && !File.Exists(loaderPath))
                ActionWrappers.TryCatchDiscard(() => File.Move(backupPath, loaderPath!));
            throw;
        }
    }

    /// <summary>
    /// Picks the DLL name to install the loader as: the first supported import of the executable,
    /// preferring one that does not already exist in the game folder.
    /// </summary>
    internal static string? ChooseLoaderDllName(IEnumerable<string> imports, string[] supportedDlls, Func<string, bool> exists)
    {
        var candidates = supportedDlls.Where(x => imports.Contains(x, StringComparer.OrdinalIgnoreCase)).ToArray();
        return candidates.FirstOrDefault(x => !exists(x)) ?? candidates.FirstOrDefault();
    }

    /// <summary>Returns '[path].bak', or '[path].N.bak' when that already exists.</summary>
    internal static string GetFreeBackupPath(string path, Func<string, bool> exists)
    {
        var backupPath = $"{path}.bak";
        for (int index = 1; exists(backupPath); index++)
            backupPath = $"{path}.{index}.bak";

        return backupPath;
    }

    /// <summary>
    /// Gets the path to which the bootstrapper will be copied to should it be installed.
    /// </summary>
    /// <param name="alreadyHasAsiPlugins">True if at least 1 ASI plugin is already installed.</param>
    /// <returns>The path to which the bootstrapper will be copied to.</returns>
    public string GetBootstrapperInstallPath(out bool alreadyHasAsiPlugins)
    {
        var installFolder = GetBootstrapperInstallFolder(out alreadyHasAsiPlugins);
        var bootstrapperPath = GetBootstrapperDllPath();
        return Path.Combine(installFolder, Path.ChangeExtension(Path.GetFileName(bootstrapperPath), PluginExtension));
    }

    /// <summary>
    /// Gets the path of the bootstrapper DLL to copy.
    /// </summary>
    public string GetBootstrapperDllPath()
    {
        return Is64Bit(ApplicationConfig.GetAbsoluteAppLocation(Application))
            ? IoC.Get<LoaderConfig>().Bootstrapper64Path
            : IoC.Get<LoaderConfig>().Bootstrapper32Path;
    }

    /// <summary>
    /// Returns true if ASI loader is already installed, else false.
    /// This check works by checking the existence of ASI files in a supported directory.
    /// </summary>
    private bool AreAnyAsiPluginsInstalled(out string? modPath)
    {
        var appDirectory = Path.GetDirectoryName(ApplicationConfig.GetAbsoluteAppLocation(Application));
        foreach (var directory in AsiCommonDirectories)
        {
            var directoryPath = Path.Combine(appDirectory!, directory);

            if (!Directory.Exists(directoryPath))
                continue;

            if (!Directory.GetFiles(directoryPath).Any(x => x.EndsWith(PluginExtension, StringComparison.OrdinalIgnoreCase)))
                continue;

            modPath = directoryPath;
            return true;
        }

        modPath = null;
        return false;
    }

    /// <summary>
    /// Gets the folder to install the bootstrapper to.
    /// Returned folder should be created if it did not previously exist.
    /// </summary>
    /// <param name="alreadyHasAsiPlugins">Whether a supported folder with at least one ASI Plugin already exists. Assume loader already installed if it does.</param>
    private string GetBootstrapperInstallFolder(out bool alreadyHasAsiPlugins)
    {
        alreadyHasAsiPlugins = false;

        if (AreAnyAsiPluginsInstalled(out string? installPath))
        {
            alreadyHasAsiPlugins = true;
            return installPath!;
        }

        var appDirectory    = Path.GetDirectoryName(ApplicationConfig.GetAbsoluteAppLocation(Application));
        var pluginDirectory = Path.Combine(appDirectory!, AsiCommonDirectories[0]);
        return pluginDirectory;
    }

    private void DeployBootstrapper(string bootstrapperInstallPath)
    {
        var bootstrapperDir = Path.GetDirectoryName(bootstrapperInstallPath);

        if (!Directory.Exists(bootstrapperDir))
        {
            try
            {
                Directory.CreateDirectory(bootstrapperDir!);
            }
            catch (Exception e)
            {
                throw new IOException(string.Format(Resources.BootstrapperCreateDirectoryError.Get(), e.Message));
            }
        }

        File.Copy(GetBootstrapperDllPath(), bootstrapperInstallPath, true);
    }

    /// <summary>
    /// Get name of first DLL file using which ASI loader can be installed.
    /// </summary>
    /// <param name="peParser">Parsed PE file.</param>
    private string? GetFirstSupportedDllFile(BasicPeParser peParser)
    {
        string? GetSupportedDll(BasicPeParser file, string[] supportedDlls)
        {
            var names = file.GetImportDescriptorNames();
            return supportedDlls.FirstOrDefault(x => names.Contains(x, StringComparer.OrdinalIgnoreCase));
        }

        return GetSupportedDll(peParser, peParser.Is32BitHeader ? AsiLoaderSupportedDll32 : AsiLoaderSupportedDll64);
    }

    /// <summary>
    /// Extracts the ASI loader to a given path.
    /// </summary>
    /// <param name="filePath">Absolute file path to extract loader to.</param>
    /// <param name="is64bit">Whether loader is 64 bit or not.</param>
    private void ExtractAsiLoader(string filePath, bool is64bit)
    {
        var libraryDirectory = Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location);
        var compressedLoaderPath = $"{libraryDirectory}/Loader/Asi/UltimateAsiLoader.7z";
            
        // Extract to a temporary file so a failure cannot leave a truncated DLL that the game would load.
        // The name is unique and created new, so a file of the same name already in the game folder is never touched.
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        var createdTempFile = false;
        try
        {
            using (var archive = new SevenZipExtractor(compressedLoaderPath))
            using (var writeStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdTempFile = true;
                archive.ExtractFile(is64bit ? "ASILoader64.dll" : "ASILoader32.dll", writeStream);
            }

            File.Move(tempPath, filePath);
        }
        catch
        {
            if (createdTempFile)
                ActionWrappers.TryCatchDiscard(() => File.Delete(tempPath));
            throw;
        }
    }

    #region Constants
    private static string PluginExtension = ".asi";

    private static readonly string[] AsiLoaderSupportedDll32 = 
    {
        "version.dll",
        "winmm.dll",
        "wininet.dll",
        "vorbisFile.dll",
        "msvfw32.dll",
        "msacm32.dll",
        "xlive.dll",
        "dsound.dll",
        "dinput8.dll",
        "dinput.dll",
        "ddraw.dll",
        "d3d11.dll",
        "d3d9.dll",
        "d3d8.dll"
    };

    private static readonly string[] AsiLoaderSupportedDll64 = 
    {
        "version.dll",
        "winmm.dll",
        "wininet.dll",
        "dsound.dll",
        "dinput8.dll"
    };

    private static readonly string[] AsiCommonDirectories = 
    {
        "", // root folder
        "scripts",
        "plugins"
    };
    #endregion
}