namespace Reloaded.Mod.Loader.IO;

/// <summary>Reports configs skipped by tolerant discovery without discarding the offending path.</summary>
public static class ConfigReadDiagnostics
{
    /// <summary>Called on the reading thread for each failed config read. Subscribers must marshal UI work.</summary>
    public static event Action<string, Exception> ReadFailed;

    /// <summary>
    /// Set by a config service while it reads all configs on this thread; collects the files that could not be read
    /// because another process had them locked, so they can be kept and read again instead of being dropped.
    /// Those are not passed to <see cref="ReadFailed"/> here; the service reports them if they stay locked.
    /// </summary>
    [ThreadStatic] internal static HashSet<string> LockedPaths;

    internal static void Report(string path, Exception error)
    {
        Trace.TraceWarning($"Could not read configuration '{path}': {error.Message}");
        if (LockedPaths != null && error is IOException ioError && Utility.IOEx.IsSharingViolation(ioError))
        {
            // The config service keeps this config and reads it again shortly; it reports the file only if it stays locked.
            LockedPaths.Add(path);
            return;
        }
        var handlers = ReadFailed;
        if (handlers == null) return;
        foreach (Action<string, Exception> handler in handlers.GetInvocationList())
        {
            // A diagnostic observer must not turn one skipped config into a failed discovery.
            try { handler(path, error); }
            catch (Exception observerError) { Trace.TraceWarning($"Config diagnostic observer failed: {observerError.Message}"); }
        }
    }
}
