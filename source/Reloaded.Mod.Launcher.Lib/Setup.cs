using Application = System.Windows.Application;
using Environment = System.Environment;

namespace Reloaded.Mod.Launcher.Lib;

/// <summary>
/// Contains all code for setting up the running of Reloaded at startup.
/// </summary>
public static class Setup
{
    private static bool _loadExecuted = false;
    private static StartupConfigServices? _configServices;

    /// <summary>
    /// Sets up the overall application state for either running or testing.
    /// Note: This method uses Task.Delay for waiting the minimum splash delay without blocking the thread, it is synchronous.
    /// </summary>
    /// <param name="updateText">A function that updates the visible text onscreen.</param>
    /// <param name="minimumSplashDelay">Minimum amount of time to wait to complete the loading process.</param>
    /// <param name="backgroundTasks">Contains all background tasks.</param>
    public static async Task SetupApplicationAsync(Action<string> updateText, int minimumSplashDelay, List<Task> backgroundTasks)
    {
        if (!_loadExecuted)
        {
            // Benchmark load time.
            _loadExecuted = true;
            Stopwatch watch = new Stopwatch();
            watch.Start();

            // Allow for debugging before crashing.
            AppDomain.CurrentDomain.UnhandledException += CurrentDomainOnUnhandledException;
            var setupServicesTask = SetupServicesAsync();
            RegisterReloadedProtocol();
            RegisterR2PackProtocol();
            RegisterR2Pack();

            updateText(Resources.SplashCreatingDefaultConfig.Get());
            backgroundTasks.Add(UpdateDefaultConfig()); // Fire and forget.
            await CheckForMissingDependenciesAsync(); // blocks async only if missing dependencies, so no perf penalty
                
            updateText(Resources.SplashPreparingResources.Get());
            await setupServicesTask; // Required before viewmodels or any update/dependency work accesses the catalog.
            SetupViewModels();
            backgroundTasks.Add(Task.Run(CheckForUpdatesAsync));
            SetupDownloadQueue();
            Startup.ProcessPendingDownloads();

            updateText(Resources.SplashRunningSanityChecks.Get());
            backgroundTasks.Add(DoSanityTests());
            backgroundTasks.Add(Task.Run(HandleLogsAndCrashdumps));

            // Wait until splash screen time.
            updateText($"{Resources.SplashLoadCompleteIn.Get()} {watch.ElapsedMilliseconds}ms");
                
            while (watch.ElapsedMilliseconds < minimumSplashDelay)
            {
                await Task.Delay(100);
            }
        }
    }

    /// <summary>
    /// Compresses old loader log files into a zip archive.
    /// </summary>
    private static void HandleLogsAndCrashdumps()
    {
        var loaderConfig = IoC.Get<LoaderConfig>();

        // Logs (delete & compress)
        using var logCompressor = new LogFileCompressor(Paths.ArchivedLogPath);
        logCompressor.AddFiles(Paths.LogPath, TimeSpan.FromHours(loaderConfig.LogFileCompressTimeHours));
        logCompressor.DeleteOldFiles(TimeSpan.FromHours(loaderConfig.LogFileDeleteHours));

        // Crashdumps (delete)
        Directory.CreateDirectory(Paths.CrashDumpPath);
        var dumpFolders = Directory.GetDirectories(Paths.CrashDumpPath);
        var now = DateTime.UtcNow;
        foreach (var folder in dumpFolders)
        {
            var timeElapsed = now - Directory.GetLastWriteTimeUtc(folder);
            if (timeElapsed.TotalHours > loaderConfig.CrashDumpDeleteHours)
                IOEx.TryDeleteDirectory(folder);
        }
    }

    /// <summary>
    /// Checks for missing mod loader dependencies.
    /// </summary>
    private static async Task CheckForMissingDependenciesAsync()
    {
        var loaderConfig = IoC.Get<LoaderConfig>();
        var vm = await MissingCoreDependencyDialogViewModel.CreateAsync(Path.GetDirectoryName(loaderConfig.LauncherPath)!);
        if (!vm.MissingDependencies)
            return;
        
        // ReSharper disable once MethodHasAsyncOverload
        ActionWrappers.ExecuteWithApplicationDispatcher(() =>
        {
            Actions.ShowMissingCoreDependencyDialog(vm);
        });
    }

    /// <summary>
    /// Tries to find all incompatible mods to the current application config's set of mods.
    /// Sanity check after loading mod sets.
    /// </summary>
    /// <param name="mods">The mods to check compatibility for.</param>
    /// <param name="incompatibleMods">List of incompatible mods.</param>
    /// <param name="application">The application for which to check compatibility.</param>
    public static bool TryGetIncompatibleMods(PathTuple<ApplicationConfig> application, IEnumerable<PathTuple<ModConfig>> mods, out List<PathTuple<ModConfig>> incompatibleMods)
    {
        var enabledModIds = application.Config.EnabledMods;
        incompatibleMods = new List<PathTuple<ModConfig>>(enabledModIds.Length);

        foreach (var enabledModId in enabledModIds)
        {
            // ReSharper disable once PossibleMultipleEnumeration
            var mod = mods.FirstOrDefault(x => x.Config.ModId == enabledModId);
            if (mod == null)
                continue;

            if (!mod.Config.SupportedAppId.Contains(application.Config.AppId, StringComparer.OrdinalIgnoreCase))
                incompatibleMods.Add(mod);
        }

        return incompatibleMods.Count > 0;
    }

    /// <summary>
    /// Quickly checks for any missing dependencies amongst available mods
    /// and opens a menu allowing to download if mods are unavailable.
    /// </summary>
    /// <returns>True if there are missing deps, else false.</returns>
    public static async Task CheckForMissingModDependenciesAsync()
    {
        var deps = Update.CheckMissingDependencies();
        if (!deps.AllAvailable)
        {
            try
            {
                await Update.ResolveMissingPackagesAsync();
            }
            catch (Exception)
            {
                // ignored
            }
        }
    }

    /// <summary>
    /// Tests possible error cases.
    /// </summary>
    private static Task DoSanityTests()
    {
        // Needs to be ran after SetupViewModelsAsync
        var apps = IoC.GetConstant<ApplicationConfigService>().GetSnapshot();
        var mods = IoC.GetConstant<ModConfigService>().GetSnapshot();
        
        // Unprotect all MS Store titles if needed.
        foreach (var app in apps)
        {
            if (app.Config.IsMsStore)
            {
                TryUnprotectGamePassGame.TryIgnoringErrors(app.Config.AppLocation);
            }
        }
        
        // Enforce compatibility non-async, since this is unlikely to do anything.
        foreach (var app in apps)
            EnforceModCompatibility(app, mods);

        // Checking bootstrappers could add I/O overhead on cold boot, delegate to threadpool.
        void UpdateBootstrappers()
        {
            var updatedBootstrappers = new List<string>();
            foreach (var app in apps)
            {
                try
                {
                    var deployer = new AsiLoaderDeployer(app);
                    var bootstrapperInstallPath = deployer.GetBootstrapperInstallPath(out _);
                    if (!File.Exists(bootstrapperInstallPath)) 
                        continue;

                    var updater = new BootstrapperUpdateChecker(bootstrapperInstallPath);
                    try
                    {
                        if (!updater.NeedsUpdate()) 
                            continue;
                    }
                    catch (Exception) { /* ignored */ }

                    var bootstrapperSourcePath = deployer.GetBootstrapperDllPath();
                    try
                    {
                        File.Copy(bootstrapperSourcePath, bootstrapperInstallPath, true);
                        updatedBootstrappers.Add(app.Config.AppName);
                    }
                    catch (Exception) { /* ignored */ }
                }
                catch (Exception) { /* ignored */ }
            }

            if (updatedBootstrappers.Count <= 0) 
                return;

            ActionWrappers.ExecuteWithApplicationDispatcher(() =>
            {
                var title = Resources.BootstrapperUpdateTitle.Get();
                var description = string.Format(Resources.BootstrapperUpdateDescription.Get(), String.Join('\n', updatedBootstrappers));
                Actions.DisplayMessagebox.Invoke(title, description);
            });
        }

        return Task.Run(UpdateBootstrappers);
    }

    private static void RegisterReloadedProtocol()
    {
        var path = $@"Software\Classes\{Constants.ReloadedProtocol}";
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser, path, "", $"URL:{Constants.ReloadedProtocol}");
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser, path, "URL Protocol", "");
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser, path + @"\shell\open\command", "",
            $"\"{Path.ChangeExtension(Assembly.GetEntryAssembly()!.Location, ".exe")}\" {Constants.ParameterDownload} %1");
    }

    private static void RegisterR2PackProtocol()
    {
        var path = $@"Software\Classes\{Constants.ReloadedPackProtocol}";
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser, path, "", $"URL:{Constants.ReloadedPackProtocol}");
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser, path, "URL Protocol", "");
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser, path + @"\shell\open\command", "",
            $"\"{Path.ChangeExtension(Assembly.GetEntryAssembly()!.Location, ".exe")}\" {Constants.ParameterR2PackDownload} %1");
    }

    private static void RegisterR2Pack()
    {
        StartupWrites.SetStringValueIfChanged(Registry.CurrentUser,
            $@"Software\Classes\{Loader.Update.Packs.Constants.Extension}\shell\open\command", "",
            $"\"{Path.ChangeExtension(Assembly.GetEntryAssembly()!.Location, ".exe")}\" {Constants.ParameterR2Pack} \"%1\"");
    }

    private static void CurrentDomainOnUnhandledException(object sender, UnhandledExceptionEventArgs e) => Errors.HandleException((Exception) e.ExceptionObject);

    /// <summary>
    /// Updates the default config.
    /// </summary>
    private static async Task UpdateDefaultConfig()
    {
        var config = IoC.Get<LoaderConfig>();
        SetLoaderPaths(config, Paths.CurrentProgramFolder);
        await StartupWrites.SaveLoaderConfigIfChangedAsync(config, Paths.LoaderConfigPath).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets up services which can be used by the various viewmodels.
    /// </summary>
    internal static async Task SetupServicesAsync()
    {
        var config = IoC.Get<LoaderConfig>();
        var owner = Actions.SynchronizationContext;
        // Let the initial render/loaded work run before starting discovery. Never queue scans at Send priority.
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        var services = await StartupConfigServices.CreateAsync(config, owner).ConfigureAwait(false);
        try
        {
            var processWatcher = await Task.Run(IProcessWatcher.Get).ConfigureAwait(false);
            await ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(() =>
            {
                IoC.BindToConstant(processWatcher);
                IoC.BindToConstant(services.Applications);
                IoC.BindToConstant(services.Mods);
                IoC.BindToConstant(services.Users);
                _configServices = services;
            }).ConfigureAwait(false);
        }
        catch { services.Dispose(); throw; }
    }

    /// <summary>Stops catalog monitoring before the application dispatcher shuts down.</summary>
    public static void ShutdownConfigServices() => Interlocked.Exchange(ref _configServices, null)?.Dispose();

    /// <summary>
    /// Sets up viewmodels to be used in the individual mod loader pages.
    /// </summary>
    private static void SetupViewModels()
    {
        var config = IoC.Get<LoaderConfig>();
        IoC.GetConstant<MainPageViewModel>();
        IoC.BindToConstant<IModPackImageConverter>(new LazyModPackImageConverter(() => new JxlImageConverter()));

        try
        {
            IoC.BindToConstant(new AggregateNugetRepository(config.NuGetFeeds));
        }
        catch (Exception)
        {
            // Probably no internet access. 
        }
    }

    /// <summary>
    /// Sets up the download queue. Downloaded mods are checked for compatibility
    /// and their missing dependencies are downloaded.
    /// </summary>
    private static void SetupDownloadQueue()
    {
        var queue = IoC.GetConstant<DownloadQueueViewModel>();
        var modConfigService = IoC.Get<ModConfigService>();
        var validatedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Queue events run on download threads. Read the mods through snapshots; the indexes belong to the UI thread.
        queue.ItemStarted += item =>
        {
            item.Tag = modConfigService.GetSnapshot().Select(x => x.Config.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        };

        queue.ItemCompleted += item =>
        {
            // Refresh, so the new mod shows up. Reads here, publishes on the UI thread.
            try { modConfigService.ForceRefresh(); }
            catch (Exception) { /* ignored */ }

            var mods = modConfigService.GetSnapshot();

            // Dependencies are checked by the resolver that queued them, unless retried by hand.
            if (item.IsDependency && !item.WasRetried)
            {
                // Mark as validated, so another download finishing at the same time doesn't prompt for it.
                var depMod = string.IsNullOrEmpty(item.DownloadedFolder) ? null :
                    mods.FirstOrDefault(x => string.Equals(Path.GetDirectoryName(x.Path), item.DownloadedFolder, StringComparison.OrdinalIgnoreCase));
                if (depMod != null)
                {
                    lock (validatedMods)
                        validatedMods.Add(depMod.Config.ModId);
                }

                return;
            }

            // Fetch dependencies before the compatibility prompt, so they don't wait on it.
            Update.RequestResolveMissingPackages();

            // Check compatibility of mods added by this download.
            if (item.Tag is HashSet<string> modsBefore)
            {
                foreach (var mod in mods)
                {
                    if (modsBefore.Contains(mod.Config.ModId))
                        continue;

                    lock (validatedMods)
                    {
                        if (!validatedMods.Add(mod.Config.ModId))
                            continue;
                    }

                    ActionWrappers.ExecuteWithApplicationDispatcher(() =>
                    {
                        ModValidationHelper.ValidateModAppCompatibility(mod, IoC.Get<ApplicationConfigService>(), modConfigService);
                    });
                }
            }
        };
    }

    /// <summary>
    /// Sets the Reloaded Mod Loader DLL paths for a launcher config.
    /// </summary>
    private static void SetLoaderPaths(LoaderConfig config, string launcherDirectory)
    {
        if (String.IsNullOrEmpty(launcherDirectory))
            throw new DllNotFoundException("The provided launcher directory is null or empty. This is a bug. Report this to the developer.");

        config.UpdatePaths(launcherDirectory, Resources.ErrorLoaderNotFound.Get());
        
        // Update Environment Variables
        Task.Run(() =>
        {
            var directory = config.GetModConfigDirectory();
            if (!string.Equals(Environment.GetEnvironmentVariable("RELOADEDIIMODS", EnvironmentVariableTarget.User), directory, StringComparison.Ordinal))
                Environment.SetEnvironmentVariable("RELOADEDIIMODS", directory, EnvironmentVariableTarget.User);
        });
    }

    /// <summary>
    /// Checks for mod loader updates.
    /// </summary>
    private static async Task CheckForUpdatesAsync()
    {
        // This optional background task does not gate the splash or type initialization.
        // Preserve quiet offline startup without caching a failed probe for the whole session.
        if (!Update.HasInternetConnection || !await Update.CheckForInternetConnectionAsync().ConfigureAwait(false))
            return;

        // The action below is destructive.
        // It may remove update metadata for missing dependencies.
        // Don't run this unless we have all the mods.
        if (Update.CheckMissingDependencies(refresh: false).AllAvailable)
            await DependencyMetadataWriterFactory.ExecuteAllAsync(IoC.Get<ModConfigService>());

        await Update.CheckForLoaderUpdatesAsync();
        await Task.Run(Update.CheckForModUpdatesAsync);
        await CheckForMissingModDependenciesAsync();
    }

    /// <summary>
    /// Enforces that all mods are compatible with a given application.
    /// </summary>
    /// <param name="applicationTuple">The application to enforce all mods are compatible for.</param>
    /// <param name="items">The mods to ensure are compatible.</param>
    public static void EnforceModCompatibility(PathTuple<ApplicationConfig> applicationTuple, IEnumerable<PathTuple<ModConfig>> items)
    {
        if (!TryGetIncompatibleMods(applicationTuple, items, out var incompatibleMods))
            return;

        foreach (var modId in incompatibleMods)
        {
            var supportedAppIds = new List<string>(modId.Config.SupportedAppId) { applicationTuple.Config.AppId };
            modId.Config.SupportedAppId = supportedAppIds.ToArray();
            modId.Save();
        }
    }
}
