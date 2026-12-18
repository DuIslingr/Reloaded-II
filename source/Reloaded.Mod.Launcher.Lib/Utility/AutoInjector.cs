namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>
/// Class that provides automatic injection to applications with the feature enabled.
/// </summary>
public class AutoInjector
{
    private readonly ApplicationConfigService _configService;
    private readonly IProcessWatcher _processWatcher;

    /* Construction */

    /// <summary/>
    public AutoInjector(ApplicationConfigService configService)
    {
        _configService  = configService;
        _processWatcher = IoC.GetConstant<IProcessWatcher>();
        _processWatcher.OnNewProcess += ProcessWatcherOnOnNewProcess;
    }

    /* Implementation */
    private void ProcessWatcherOnOnNewProcess(Process newProcess)
    {
        try
        {
            string fullPath = newProcess.GetExecutablePath();
            var config = _configService.GetSnapshot().FirstOrDefault(x => string.Equals(ApplicationConfig.GetAbsoluteAppLocation(x), fullPath, StringComparison.OrdinalIgnoreCase));
            if (config != null && config.Config.AutoInject)
            {
                // The watcher raises this on its own thread (holding its lock) and disposes the borrowed
                // process afterwards, so inject on a worker with our own process object; the
                // parameterless Inject bounds the loader wait.
                // Open our own handle now and check the path again through it: while the handle is open the
                // process ID can't be given to another process, so the worker injects into the one checked here.
                var process = Process.GetProcessById(newProcess.Id);
                try
                {
                    _ = process.Handle;
                    if (!string.Equals(process.GetExecutablePath(), fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        process.Dispose();
                        return;
                    }
                }
                catch
                {
                    process.Dispose();
                    throw;
                }

                _ = Task.Run(() =>
                {
                    using (process)
                    {
                        try
                        {
                            if (process.HasExited)
                                return;

                            using var appInjector = new ApplicationInjector(process);
                            appInjector.Inject();
                        }
                        catch (Exception) { /* Ignored */ }
                    }
                });
            }
        }
        catch (Exception)
        {
            // Ignored
        }
    }
}