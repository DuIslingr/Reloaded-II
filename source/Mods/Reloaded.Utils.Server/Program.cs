namespace Reloaded.Utils.Server;

public class Program : IMod
{
    /// <summary>
    /// Used for writing text to the Reloaded log.
    /// </summary>
    private ILogger _logger = null!;

    /// <summary>
    /// Provides access to the mod loader API.
    /// </summary>
    private IModLoader _modLoader = null!;

    /// <summary>
    /// Stores the contents of your mod's configuration. Automatically updated by template.
    /// </summary>
    private Config _configuration = null!;
    
    /// <summary>
    /// Configuration of the current mod.
    /// </summary>
    private IModConfig _modConfig = null!;

    /// <summary>
    /// Encapsulates your mod logic.
    /// </summary>
    private LiteNetLibServer? _lnlServer = null!;

    /// <summary>
    /// Orders server creation, configuration updates and unload, which arrive on different threads.
    /// </summary>
    private readonly object _serverLock = new();

    /// <summary>
    /// Set once the mod is unloaded; a server created after that point is disposed straight away.
    /// </summary>
    private bool _unloaded;

    /// <summary>
    /// Serialises server restarts. Restarting stops the transport, which waits for its receive thread, and a request on
    /// that thread can unload this mod; so <see cref="Unload"/> never waits for this lock, and <see cref="_serverLock"/>
    /// is never held while restarting.
    /// </summary>
    private readonly object _restartLock = new();

    /// <summary>
    /// True while a restart is in progress. Guarded by <see cref="_serverLock"/>.
    /// </summary>
    private bool _restarting;

    /// <summary>
    /// A server that was unloaded during a restart; the restarting thread disposes it when it finishes.
    /// Guarded by <see cref="_serverLock"/>.
    /// </summary>
    private LiteNetLibServer? _disposeAfterRestart;

    /// <summary>
    /// Entry point for your mod.
    /// </summary>
    public async void StartEx(IModLoaderV1 loaderApi, IModConfigV1 modConfig)
    {
        // For more information about this template, please see
        // https://reloaded-project.github.io/Reloaded-II/ModTemplate/
        _modLoader = (IModLoader)loaderApi;
        _modConfig = (IModConfig)modConfig;
        _logger = (ILogger)_modLoader.GetLogger();

        // This is async void, so anything thrown here would surface on the thread pool and take down the game.
        try
        {
            // Your config file is in Config.json.
            // Need a different name, format or more configurations? Modify the `Configurator`.
            // If you do not want a config, remove Configuration folder and Config class.
            try
            {
                var configurator = new Configurator(_modLoader.GetModConfigDirectory(_modConfig.ModId));
                _configuration = configurator.GetConfiguration<Config>(0);
                _configuration.ConfigurationUpdated += OnConfigurationUpdated;
            }
            catch (Exception ex)
            {
                _logger.WriteLine($"[{_modConfig.ModId}] Failed to read configuration, using defaults until the game is restarted: {ex.Message}");
                _configuration = new Config();
            }

            // Start the server on another thread so we don't delay startup with JIT overhead.
            var startConfig = _configuration;
            var server = await Task.Run(() =>
            {
                var created = LiteNetLibServer.Create(_logger, _modLoader, startConfig);
                WarmUpSerialization();
                return created;
            });
            bool unloaded;
            lock (_serverLock)
            {
                unloaded = _unloaded;
                if (!unloaded)
                    _lnlServer = server;
            }

            // Disposing stops the transport, which waits for its receive thread, so don't hold the lock for it.
            if (unloaded)
            {
                server.Dispose();
                return;
            }

            // Apply a configuration that arrived while the server was being created.
            if (!ReferenceEquals(startConfig, _configuration))
                RestartServer();
        }
        catch (Exception ex)
        {
            _logger.WriteLine($"[{_modConfig.ModId}] Failed to start server: {ex.Message}\n{ex.StackTrace}");
        }
    }

    private void OnConfigurationUpdated(IConfigurable obj)
    {
        lock (_serverLock)
        {
            // A reload that raced with Unload created a new watcher; stop it too.
            if (_unloaded)
            {
                ((Config)obj).DisposeEvents();
                return;
            }

            // Replace configuration with new.
            _configuration = (Config)obj;
            _logger.WriteLine($"[{_modConfig.ModId}] Config Updated: Restarting Server!");
        }

        RestartServer();
    }

    /// <summary>
    /// Restarts the server with the latest configuration, unless the mod has been unloaded.
    /// </summary>
    private void RestartServer()
    {
        lock (_restartLock)
        {
            LiteNetLibServer? server;
            Config configuration;
            lock (_serverLock)
            {
                if (_unloaded || _lnlServer == null)
                    return;

                server = _lnlServer;
                configuration = _configuration;
                _restarting = true;
            }

            try { server.RestartWithConfig(configuration); }
            catch (Exception ex) { _logger.WriteLine($"[{_modConfig.ModId}] Failed to restart server: {ex.Message}"); }
            finally
            {
                LiteNetLibServer? unloadedServer;
                lock (_serverLock)
                {
                    _restarting = false;
                    unloadedServer = _disposeAfterRestart;
                    _disposeAfterRestart = null;
                }

                unloadedServer?.Dispose();
            }
        }
    }

    /// <summary>
    /// Serializes and deserializes a dummy loaded-mods response, so its serializer is generated and compiled now
    /// rather than while the first client waits for an answer.
    /// </summary>
    private void WarmUpSerialization()
    {
        try
        {
            var mods = new[] { new Reloaded.Mod.Interfaces.Structs.ModInfo(Reloaded.Mod.Interfaces.Structs.Enums.ModState.Running, new Reloaded.Mod.Loader.Server.Messages.Structures.Config.ModConfig(), true, true) };
            var response = new GetLoadedModsResponse(mods);
            using (response.Serialize(ref response)) { }

            var serializer = response.GetSerializer();
            var buffer = new System.Buffers.ArrayBufferWriter<byte>();
            serializer.Serialize(ref response, buffer);
            serializer.Deserialize(buffer.WrittenMemory.ToArray());
        }
        catch (Exception ex)
        {
            // Only costs the first request some time.
            _logger.WriteLine($"[{_modConfig.ModId}] Failed to prepare message serialization: {ex.Message}");
        }
    }

    /* Mod loader actions. */
    public void Suspend() { /* Not Implemented */ }

    public void Resume() { /* Not Implemented */ }

    public void Unload()
    {
        LiteNetLibServer? server;
        lock (_serverLock)
        {
            _unloaded = true;

            // Stop watching the config file, so later edits don't restart a disposed server.
            if (_configuration != null)
            {
                _configuration.ConfigurationUpdated -= OnConfigurationUpdated;
                _configuration.DisposeEvents();
            }

            server = _lnlServer;
            _lnlServer = null;

            // This can run on the server's receive thread while a restart waits for that thread to stop,
            // so don't wait for the restart: it disposes the server when it is done.
            if (_restarting)
            {
                _disposeAfterRestart = server;
                return;
            }
        }

        server?.Dispose();
    }

    /*  If CanSuspend == false, suspend and resume button are disabled in Launcher and Suspend()/Resume() will never be called.
        If CanUnload == false, unload button is disabled in Launcher and Unload() will never be called.
    */
    public bool CanUnload() => true;
    public bool CanSuspend() => false;

    /* Automatically called by the mod loader when the mod is about to be unloaded. */
    public Action Disposing { get; } = null!;
}