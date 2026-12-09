namespace Reloaded.Mod.Loader.IO;

/// <summary>Reports configs skipped by tolerant discovery without discarding the offending path.</summary>
public static class ConfigReadDiagnostics
{
    /// <summary>Called on the reading thread for each failed config read. Subscribers must marshal UI work.</summary>
    public static event Action<string, Exception> ReadFailed;

    internal static void Report(string path, Exception error)
    {
        Trace.TraceWarning($"Could not read configuration '{path}': {error.Message}");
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
