using System;
using System.Linq;
using System.Threading.Tasks;
using ConsoleProgressBar;
using Reloaded.Mod.Installer.DependencyInstaller.IO;
using Reloaded.Mod.Installer.Lib;

namespace Reloaded.Mod.Installer.Cli;

public static class Cli
{
    public static Settings Settings;
    
    /// <summary/>
    /// <param name="args">Command line arguments.</param>
    /// <param name="exitCode">Process exit code for the CLI install: 0 on success, 1 on failure.</param>
    /// <returns>True if application was executed in CLI. Else false, it should be ran in GUI.</returns>
    public static bool TryRunCli(string[] args, out int exitCode)
    {
        // Note: This code is kind of jank, mostly hackily put together. Sorry!
        //       I was in a rush.
        Settings = Settings.GetSettings(args);
        
        // Handle special case of dependency only install. It takes priority over --nogui wherever it appears.
        if (args.Any(arg => arg.Equals("--dependenciesOnly", StringComparison.OrdinalIgnoreCase)))
        {
            exitCode = InstallDependenciesOnly();
            return true;
        }

        if (args.Any(arg => arg.Equals("--nogui")))
        {
            exitCode = InstallInCli();
            return true;
        }

        exitCode = 0;
        return false;
    }

    private static int InstallDependenciesOnly()
    {
        var model = new MainWindowViewModel();
        using var progressBar = SetupCliInstall("Installing (Dependencies Only)", model);
        using var temporaryFolder = new TemporaryFolderAllocation();
        Console.WriteLine($"Using Temporary Folder: {temporaryFolder.FolderPath}");
        Settings.InstallLocation = temporaryFolder.FolderPath; // Ensure Legacy Behaviour
        Settings.IsManuallyOverwrittenLocation = true; // Don't let the Proton default (Desktop) replace the temporary folder.
        Settings.HideNonErrorGuiMessages = true;
        Settings.CreateShortcut = false;
        Settings.StartReloaded = false;
        return Task.Run(() => model.InstallReloadedAsync(Settings)).Result ? 0 : 1;
    }

    internal static int InstallInCli()
    {
        var model = new MainWindowViewModel();
        using var progressBar = SetupCliInstall("Installing (No GUI)", model);
        return Task.Run(() => model.InstallReloadedAsync(Settings)).Result ? 0 : 1;
    }

    private static ProgressBar SetupCliInstall(string progressText, MainWindowViewModel model)
    {
        var progressBar = new ProgressBar();
        var progress = progressBar.HierarchicalProgress;
        model.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(model.Progress))
                progress.Report(model.Progress / 100.0f, progressText);
        };

        return progressBar;
    }
}