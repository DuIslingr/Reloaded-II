namespace Reloaded.Mod.Loader.IO.Utility;

/// <summary>Coordinates in-process config byte reads and atomic commits, never user serialization code.</summary>
internal static class ConfigFileAccess
{
    // A lease covers one bounded open and read, or one bounded move (each retries for at most
    // IOEx.SharingRetryBudgetMs), so wait long enough for a few of those to finish one after another.
    private const int WaitMs = 10_000;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Entries = new(
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static IDisposable Enter(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        var entry = Rent(path);
        try
        {
            if (!entry.Semaphore.Wait(WaitMs, token)) throw Busy(path);
            return new Lease(path, entry);
        }
        catch { Return(path, entry); throw; }
    }

    public static async Task<IDisposable> EnterAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        var entry = Rent(path);
        try
        {
            if (!await entry.Semaphore.WaitAsync(WaitMs, token).ConfigureAwait(false))
                throw Busy(path);
            return new Lease(path, entry);
        }
        catch { Return(path, entry); throw; }
    }

    // Reported as a sharing violation, so callers treat the file like one another process has locked
    // (config services keep the current entry and read it again later) instead of as unreadable.
    private static IOException Busy(string path) =>
        new($"Timed out waiting for configuration IO: '{path}'.", unchecked((int)0x80070020));

    private static Entry Rent(string path)
    {
        lock (Gate)
        {
            if (!Entries.TryGetValue(path, out var entry)) Entries[path] = entry = new Entry();
            entry.Users++;
            return entry;
        }
    }

    private static void Return(string path, Entry entry)
    {
        lock (Gate)
        {
            if (--entry.Users != 0) return;
            Entries.Remove(path);
            entry.Semaphore.Dispose();
        }
    }

    private sealed class Entry
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int Users;
    }

    private sealed class Lease : IDisposable
    {
        private readonly string _path;
        private Entry _entry;
        public Lease(string path, Entry entry) { _path = path; _entry = entry; }
        public void Dispose()
        {
            var entry = Interlocked.Exchange(ref _entry, null);
            if (entry == null) return;
            entry.Semaphore.Release();
            Return(_path, entry);
        }
    }
}
