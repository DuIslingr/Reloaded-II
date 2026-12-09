global using System.IO.MemoryMappedFiles;
global using System.Runtime.Versioning;
using Reloaded.Mod.Loader.IPC;

namespace Reloaded.Mod.Loader;

// Owned protocol fixture, hosted by the unchanged official bootstrapper.
public static class EntryPoint
{
    private static ReloadedMappedFile _file;
    public static int Initialize(IntPtr argument, int argumentSize)
    {
        _file = new ReloadedMappedFile(Environment.ProcessId);
        var mode = Environment.GetEnvironmentVariable("RELOADED_READINESS_OUTCOME");
        if (mode == "legacy-ready") _file.SetInitialized(true);
        if (mode == "deferred")
        {
            _file.BeginInitialization();
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RELOADED_PERF_SLOW_ROOT"), "deferred-published.txt"), "deferred");
            _file.SetInitializationStatus(LoaderInitializationStatus.Deferred);
        }
        if (mode == "unsupported")
        {
            using var map = MemoryMappedFile.OpenExisting(ReloadedMappedFile.GetMappedFileNameForPid(Environment.ProcessId));
            using var view = map.CreateViewAccessor();
            view.Write(ReloadedLoaderState.ProtocolVersionOffset, 2);
            _file.SetInitialized(true);
        }
        return 0;
    }
}
