using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;
using Microsoft.Win32;
using Reloaded.Mod.Installer.Lib.Utilities;
using static Windows.Win32.PInvoke;
using static Reloaded.Mod.Installer.DependencyInstaller.DependencyInstaller;
using Path = System.IO.Path;

namespace Reloaded.Mod.Installer.Lib;

public class MainWindowViewModel : ObservableObject
{
    /// <summary>
    /// The current step of the download process.
    /// </summary>
    public int CurrentStepNo { get; set; }

    /// <summary>
    /// Current production step.
    /// </summary>
    public string CurrentStepDescription { get; set; } = "";

    /// <summary>
    /// The current setup progress.
    /// Range 0 - 100.0f.
    /// </summary>
    public double Progress { get; set; }

    /// <summary>
    /// A cancellation token allowing you to cancel the download operation.
    /// </summary>
    public CancellationTokenSource CancellationToken { get; } = new();

    /// <returns>True if Reloaded was installed, false if the install was aborted, cancelled or failed.</returns>
    public async Task<bool> InstallReloadedAsync(Settings settings)
    {
        // Note: All of this code is terrible, I don't have the time to make it good.
        
        // ReSharper disable InconsistentNaming
        const uint MB_OK = 0x0;
        const uint MB_ICONINFORMATION = 0x40;
        // ReSharper restore InconsistentNaming
        
        // Handle Proton specific customizations.
        var protonTricksSuffix = GetProtontricksSuffix();
        var isProton = !string.IsNullOrEmpty(protonTricksSuffix);
        OverrideInstallLocationForProton(settings, protonTricksSuffix, out var nativeInstallFolder, out var userName);
        
        // Check for existing installation. Any file or folder counts, because a failed install below
        // deletes everything in the install folder.
        var installFolderExisted = Directory.Exists(settings.InstallLocation);
        if (installFolderExisted && Directory.EnumerateFileSystemEntries(settings.InstallLocation).Any())
        {
            Native.MessageBox(IntPtr.Zero, $"An existing installation has been detected at:\n{settings.InstallLocation}\n\n" +
                                           $"To prevent data loss, installation will be aborted.\n" +
                                           $"If you wish to reinstall, delete or move the existing installation.", "Existing Installation", MB_OK | MB_ICONINFORMATION);
            return false;
        }
        
        // Step
        Directory.CreateDirectory(settings.InstallLocation);

        using var tempDownloadDir = new TemporaryFolderAllocation();
        var progressSlicer = new ProgressSlicer(new Progress<double>(d =>
        { 
            Progress = d * 100.0;
        }));

        try
        {
            var downloadLocation = Path.Combine(tempDownloadDir.FolderPath, $"Reloaded-II.zip");

            // 0.15
            CurrentStepNo = 0;
            await DownloadReloadedAsync(downloadLocation, progressSlicer.Slice(0.15), CancellationToken.Token);
            if (CancellationToken.IsCancellationRequested)
                throw new TaskCanceledException();

            // 0.20
            CurrentStepNo = 1;
            // Extraction is synchronous; keep it off the GUI thread so the window stays responsive.
            var extractProgress = progressSlicer.Slice(0.05);
            await Task.Run(() => ExtractReloaded(settings.InstallLocation, downloadLocation, extractProgress));
            if (CancellationToken.IsCancellationRequested)
                throw new TaskCanceledException();

            // 1.00
            CurrentStepNo = 2;
            await CheckAndInstallMissingRuntimesAsync(settings.InstallLocation, tempDownloadDir.FolderPath,
                progressSlicer.Slice(0.8),
                s => { CurrentStepDescription = s; }, CancellationToken.Token);

            var executableName = IntPtr.Size == 8 ? "Reloaded-II.exe" : "Reloaded-II32.exe";
            var executablePath = CombineWithForwardSlash(settings.InstallLocation, executableName);
            var nativeExecutablePath = CombineWithForwardSlash(nativeInstallFolder, executableName);
            var shortcutPath = CombineWithForwardSlash(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Reloaded-II.lnk");

            // For Proton/Wine, create a shortcut up one folder above install location.
            if (!string.IsNullOrEmpty(protonTricksSuffix))
                shortcutPath = CombineWithForwardSlash(Path.GetDirectoryName(settings.InstallLocation)!, "Reloaded-II - " + SanitizeFileName(protonTricksSuffix) + ".lnk");
            
            // Without the native path of the install folder (manual destination outside Z:) the Proton
            // shortcut would point nowhere, so skip it.
            if (settings.CreateShortcut && !(isProton && string.IsNullOrEmpty(nativeInstallFolder)))
            {
                CurrentStepDescription = "Creating Shortcut";
                if (!isProton)
                    NativeShellLink.MakeShortcut(shortcutPath, executablePath);
                else
                    MakeProtonShortcut(userName, protonTricksSuffix, shortcutPath, nativeExecutablePath);
            }

            CurrentStepDescription = "All Set";

            // On WINE, overwrite environment variables that may be inherited
            // from host permanently.
            if (WineDetector.IsWine())
            {
                ShowDotFilesInWine();
                SetEnvironmentVariable("DOTNET_ROOT", "%ProgramFiles%\\dotnet");
                SetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR", "%TEMP%\\.net");
            }

            if (!settings.HideNonErrorGuiMessages && isProton)
                Native.MessageBox(IntPtr.Zero, $"Reloaded was installed via Proton.\nYou can find it at: {(string.IsNullOrEmpty(nativeInstallFolder) ? settings.InstallLocation : nativeInstallFolder)}", "Installation Complete", MB_OK | MB_ICONINFORMATION);
            
            if (settings.StartReloaded)
            {
                // We're in an admin process; but we want to de-escalate as Reloaded-II is not
                // meant to be used in admin mode.
                StartProcessWithReducedPrivileges(executablePath);
            }

            return true;
        }
        catch (OperationCanceledException) when (CancellationToken.IsCancellationRequested)
        {
            RemoveInstallation(settings.InstallLocation, installFolderExisted);
        }
        catch (Exception e)
        {
            RemoveInstallation(settings.InstallLocation, installFolderExisted);
            Native.MessageBox(IntPtr.Zero, "There was an error in installing Reloaded.\n" +
                              $"Feel free to open an issue on github.com/Reloaded-Project/Reloaded-II if you require support.\n" +
                              $"Exception: {e}\n" +
                              $"Message: {e.Message}\n" +
                              $"Inner Exception: {e.InnerException}\n" +
                              $"Stack Trace: {e.StackTrace}", "Error in Installing Reloaded", MB_OK);
        }

        return false;
    }

    /// <summary>
    /// Removes what a failed install put in <paramref name="installLocation"/>. The folder was empty or missing when
    /// the install started, so its contents are ours; a folder the user created beforehand is kept.
    /// </summary>
    private static void RemoveInstallation(string installLocation, bool folderExisted)
    {
        if (!folderExisted)
        {
            IOEx.TryDeleteDirectory(installLocation);
            return;
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(installLocation))
                IOEx.TryDeleteDirectory(directory);

            foreach (var file in Directory.EnumerateFiles(installLocation))
            {
                try { File.Delete(file); }
                catch (Exception) { /* Ignored */ }
            }
        }
        catch (Exception) { /* Ignored */ }
    }

    private void MakeProtonShortcut(string? userName, string protonTricksSuffix, string shortcutPath, string nativeExecutablePath)
    {
        nativeExecutablePath = nativeExecutablePath.Replace('\\', '/');
        var desktopFile = 
"""
[Desktop Entry]
Name=Reloaded-II ({SUFFIX})
Exec=bash -ic {COMMAND}
Type=Application
StartupNotify=true
Comment=Reloaded II installation for {SUFFIX}
Path={RELOADEDFOLDER}
Icon={RELOADEDFOLDER}/Mods/reloaded.sharedlib.hooks/Preview.png
StartupWMClass=reloaded-ii.exe
""";
        // reloaded.sharedlib.hooks is present in all Reloaded installs after boot, so we can use that... for now.
        // Paths can contain characters special to the shell and the desktop file (e.g. "Assassin's Creed"),
        // so quote the command for bash, then quote that for the Exec key.
        var command = $"protontricks-launch --appid {Environment.GetEnvironmentVariable("STEAM_APPID")} {QuoteForShell(nativeExecutablePath)}";
        desktopFile = desktopFile.Replace("{USER}", userName);
        desktopFile = desktopFile.Replace("{SUFFIX}", protonTricksSuffix);
        desktopFile = desktopFile.Replace("{RELOADEDFOLDER}", Path.GetDirectoryName(nativeExecutablePath)!.Replace('\\', '/'));
        desktopFile = desktopFile.Replace("{COMMAND}", QuoteForDesktopExec(command));
        shortcutPath = shortcutPath.Replace('\\', '/');
        shortcutPath = shortcutPath.Replace(".lnk", ".desktop");

        try
        {
            WriteTextWithDirectory(shortcutPath, desktopFile);

            // Write `.desktop` file that integrates into shell.
            var shellShortcutPath = $@"Z:/home/{userName}/.local/share/applications/{SanitizeFileName(Path.GetFileName(shortcutPath))}";
            WriteTextWithDirectory(shellShortcutPath, desktopFile);

            // Mark as executable.
            LinuxTryMarkAsExecutable(shortcutPath);
            LinuxTryMarkAsExecutable(shellShortcutPath);
        }
        catch (FileNotFoundException e)
        {
            ThrowFailedToCreateShortcut(e);
        }
        catch (DirectoryNotFoundException e)
        {
            ThrowFailedToCreateShortcut(e);
        }
        void ThrowFailedToCreateShortcut(Exception e)
        {
            throw new Exception("Failed to create Reloaded shortcut.\n" +
                                "If you have `protontricks` installed via `flatpak`, you may need to give it FileSystem permission `flatpak override --user --filesystem=host com.github.Matoking.protontricks`", e);
        }

        static void WriteTextWithDirectory(string path, string content)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, content);
        }
    }

    /// <summary>
    /// Quotes a value as one POSIX shell word (single quotes; an embedded ' becomes '"'"').
    /// </summary>
    private static string QuoteForShell(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";

    /// <summary>
    /// Quotes a value as one argument of a desktop entry Exec key: escape ", `, $ and \ inside double quotes,
    /// then apply the string escape for backslashes (which applies before the quoting rule) and double % for field codes.
    /// </summary>
    private static string QuoteForDesktopExec(string value)
    {
        var quoted = new StringBuilder("\"");
        foreach (var c in value)
        {
            if (c is '"' or '`' or '$' or '\\')
                quoted.Append('\\');
            quoted.Append(c);
        }

        quoted.Append('"');
        return quoted.ToString().Replace("\\", "\\\\").Replace("%", "%%");
    }

    private static void LinuxTryMarkAsExecutable(string windowsPath)
    {
        windowsPath = windowsPath.Replace('\\', '/');
        windowsPath = windowsPath.Replace("Z:", "");
        var processInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c start Z:/bin/chmod +x \"{windowsPath}\"",
            UseShellExecute = true,
            CreateNoWindow = true
        };
        try 
        { 
            Process.Start(processInfo); 
        }
        catch (Exception) 
        { 
            // If the first attempt fails, try with the alternative path
            processInfo.Arguments = $"/c start Z:/usr/bin/chmod +x \"{windowsPath}\"";
            try 
            { 
                Process.Start(processInfo); 
            }
            catch (Exception) 
            { 
                // Both attempts failed
            }
        }
    }

    private static void OverrideInstallLocationForProton(Settings settings, string protonTricksSuffix, out string nativeInstallFolder, out string? userName)
    {
        nativeInstallFolder = "";
        userName = "";
        if (string.IsNullOrEmpty(protonTricksSuffix)) return;

        if (settings.IsManuallyOverwrittenLocation)
        {
            // Keep the chosen folder, but still work out what the Proton shortcut needs.
            // Wine maps Z: to the Linux root; for other drives the native path is unknown.
            userName = Environment.GetEnvironmentVariable("LOGNAME");
            var location = settings.InstallLocation.Replace('\\', '/');
            if (!string.IsNullOrEmpty(userName) && location.StartsWith("Z:/", StringComparison.OrdinalIgnoreCase))
                nativeInstallFolder = location.Substring(2);

            return;
        }

        var desktopDir = GetHomeDesktopDirectoryOnProton(out nativeInstallFolder, out userName);
        var folderName = $"Reloaded-II - {protonTricksSuffix}";

        settings.InstallLocation = CombineWithForwardSlash(desktopDir, folderName);
        nativeInstallFolder = CombineWithForwardSlash(nativeInstallFolder, folderName);
    }

    /// <summary>
    /// The download fails if no data arrives for this long. HttpClient.Timeout only covers receiving the headers.
    /// </summary>
    private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(60);

    private static async Task DownloadReloadedAsync(string downloadLocation, IProgress<double> downloadProgress, CancellationToken token)
    {
        using var client = new HttpClient();
        using var response = await client.GetAsync("https://github.com/Reloaded-Project/Reloaded-II/releases/latest/download/Release.zip", HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? 0L;
        var totalReadBytes = 0L;
        int readBytes;
        var buffer = new byte[128 * 1024];
        
        using var contentStream = await response.Content.ReadAsStreamAsync();
        using var fileStream = new FileStream(downloadLocation, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, true);
        while (true)
        {
            // Not every runtime honours the token on a pending read, so wait for it with a timer and,
            // on timeout or cancellation, dispose the response, which aborts the read.
            var readTask = contentStream.ReadAsync(buffer, 0, buffer.Length, token);
            using (var timerCancel = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var finished = await Task.WhenAny(readTask, Task.Delay(DownloadStallTimeout, timerCancel.Token));
                timerCancel.Cancel();
                if (finished != readTask)
                {
                    response.Dispose();
                    _ = readTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException($"Reloaded failed to download (no data received for {DownloadStallTimeout.TotalSeconds} seconds).");
                }
            }

            readBytes = await readTask;
            if (readBytes <= 0)
                break;

            await fileStream.WriteAsync(buffer, 0, readBytes, token);
            totalReadBytes += readBytes;
            downloadProgress?.Report(totalReadBytes * 1d / totalBytes);
        }

        if (!File.Exists(downloadLocation))
            throw new Exception("Reloaded failed to download (no file was written to disk).");
    }

    private static void ExtractReloaded(string extractFolderPath, string downloadedPackagePath, IProgress<double> slice)
    {
        ZipFile.ExtractToDirectory(downloadedPackagePath, extractFolderPath);
        if (Directory.GetFiles(extractFolderPath).Length == 0)
            throw new Exception($"Reloaded failed to download (downloaded archive was not properly extracted).");

        File.Delete(downloadedPackagePath);
        slice.Report(1);
    }
    
    private static unsafe void StartProcessWithReducedPrivileges(string executablePath)
    {
        SAFER_LEVEL_HANDLE saferHandle = default;
        try
        {
            // 1. Create a new new access token
            if (!SaferCreateLevel(SAFER_SCOPEID_USER, SAFER_LEVELID_NORMALUSER,
                    SAFER_LEVEL_OPEN, &saferHandle, null))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            if (!SaferComputeTokenFromLevel(saferHandle, null, out var newAccessToken, 0, null))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            // Set the token to medium integrity because SaferCreateLevel doesn't reduce the
            // integrity level of the token and keep it as high.
            if (!ConvertStringSidToSid("S-1-16-8192", out var psid))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            TOKEN_MANDATORY_LABEL tml = default;
            tml.Label.Attributes = SE_GROUP_INTEGRITY;
            tml.Label.Sid = (PSID)psid.DangerousGetHandle();

            var length = (uint)Marshal.SizeOf(tml);
            if (!SetTokenInformation(newAccessToken, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, &tml, length))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            // 2. Start process using the new access token
            // Cannot use Process.Start as there is no way to set the access token to use.
            // CreateProcessAsUserW may write to the command line, and the wrapper requires it to be
            // NUL terminated, so give it a writable copy that ends in '\0'. Quote the path in case it has spaces.
            Span<char> commandLine = ("\"" + executablePath + "\"\0").ToCharArray();
            STARTUPINFOW si = default;
            si.cb = (uint)sizeof(STARTUPINFOW);
            if (!CreateProcessAsUser(newAccessToken, null, ref commandLine, null, null, bInheritHandles: false, default,
                    null, null, in si, out var pi))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            CloseHandle(pi.hProcess);
            CloseHandle(pi.hThread);
        }
        catch
        {
            // WINE has no integrity levels, so starting the process directly is fine there.
            // On Windows we are elevated; let Explorer start it instead so it runs at the user's normal level.
            if (WineDetector.IsWine())
                Process.Start(executablePath);
            else
                // Full path, so a planted explorer.exe in the application or current directory can't be started elevated.
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + executablePath.Replace('/', '\\') + "\"");
        }
        finally
        {
            if (saferHandle != default)
            {
                SaferCloseLevel(saferHandle);
            }
        }
    }
    
    private static void SetEnvironmentVariable(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.Process);
        using var key = Registry.CurrentUser.OpenSubKey("Environment", true);
        if (key != null)
        {
            key.SetValue(name, value);
            Console.WriteLine($"Environment variable '{name}' set to '{value}'");
        }
        else
        {
            Console.WriteLine("Failed to open Environment key in registry");
        }
    }

    /// <summary>
    /// This suffix is appended to shortcut name and install folder.
    /// </summary>
    private static string GetProtontricksSuffix()
    {
        try
        {
            // Note: Steam games are usually installed in a folder which is a friendly name
            //       for the game. If the user is running in Protontricks, there's a high
            //       chance that the folder will be named just right, e.g. 'Persona 5 Royal'.
            return SanitizeFileName(Path.GetFileName(Environment.GetEnvironmentVariable("STEAM_APP_PATH")) ?? string.Empty);
        }
        catch (Exception)
        {
            return "";
        }
    }
    
    /// <summary>
    /// This suffix is appended to shortcut name and install folder.
    /// </summary>
    private static string GetHomeDesktopDirectoryOnProton(out string linuxPath, out string? userName)
    {
        userName = Environment.GetEnvironmentVariable("LOGNAME");
        if (userName != null)
        {
            // TODO: This is a terrible hack.
            linuxPath = $"/home/{userName}/Desktop";
            return @$"Z:/home/{userName}/Desktop";
        }

        Native.MessageBox(IntPtr.Zero, "Cannot determine username for proton installation.\n" +
                                       "Please make sure that 'LOGNAME' environment variable is set.", 
            "Error in Installing Reloaded", 0x0);
        throw new Exception("Terminated because cannot find username.");
    }

    private static void ShowDotFilesInWine()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(@"Software\Wine");
            key!.SetValue("ShowDotFiles", "Y", RegistryValueKind.String);
            Console.WriteLine("Successfully set ShowDotFiles to Y in the Wine registry.");
        }
        catch (Exception)
        {
            Native.MessageBox(IntPtr.Zero, "Failed to auto-unhide dot files in Wine.\n" +
                                           "You'll need to enter `winecfg` and check `show dot files` manually yourself.", 
                "Error in Configuring WINE", 0x0);
        }
    }
    
    /// <summary>
    /// Sanitizes a file or path name to not contain invalid chars.
    /// </summary>
    /// <returns>Sanitized file name.</returns>
    private static string SanitizeFileName(string fileName)
    {
        var invalidChars = GetInvalidFileNameChars();
        return new string(fileName.Where(x => !invalidChars.Contains(x)).ToArray());
    }
    
    // Copied from Windows version, Unix version is a subset of this.
    private static char[] GetInvalidFileNameChars() =>
    [
        '\"', '<', '>', '|', '\0',
        (char)1, (char)2, (char)3, (char)4, (char)5, (char)6, (char)7, (char)8, (char)9, (char)10,
        (char)11, (char)12, (char)13, (char)14, (char)15, (char)16, (char)17, (char)18, (char)19, (char)20,
        (char)21, (char)22, (char)23, (char)24, (char)25, (char)26, (char)27, (char)28, (char)29, (char)30,
        (char)31, ':', '*', '?', '\\', '/'
    ];

    private static string CombineWithForwardSlash(string a, string b) => Path.Combine(a, b).Replace('\\', '/');
}