using Reloaded.Mod.Installer.DependencyInstaller;
using Reloaded.Mod.Installer.DependencyInstaller.IO;

namespace Reloaded.Mod.Launcher.Lib.Utility;

internal static class SelfUpdateRuntimePreparation
{
    internal static Task PrepareAsync(Func<Task<HashSet<MissingDependency>>> find, Action notify,
        Func<HashSet<MissingDependency>, string, Task> install) => Task.Run(async () =>
    {
        var missing = await find().ConfigureAwait(false);
        if (missing.Count == 0) return;
        await ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(notify).ConfigureAwait(false);
        using var temporary = new TemporaryFolderAllocation();
        await install(missing, temporary.FolderPath).ConfigureAwait(false);
    });
}
