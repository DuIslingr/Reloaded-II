// Diagnostic source-snapshot instrumentation only; never linked into a shipping project.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text.Json;

namespace Reloaded.Mod.Launcher.Lib;

public sealed class ClientResourceProfile : EventListener
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<Guid, string> Requests = new();
    private static readonly Dictionary<string, int> Repeats = new();
    private static StreamWriter? Output;
    private static int Active, Count;
    private static bool Ready;
    private static Timer? Sampler;
    private static ClientResourceProfile? Listener;
    public static volatile bool StopRequested;
    public static int ActiveSearches;
    // Searches whose own 30 second budget expired; their results are stale and must not be measured.
    public static int TimedOutSearches;

    public static void Start()
    {
        var path = System.Environment.GetEnvironmentVariable("RELOADED_CLIENT_PROFILE")!;
        Output = new StreamWriter(path, false) { AutoFlush = true };
        Ready = true;
        Listener = new ClientResourceProfile();
        foreach (var source in EventSource.GetSources()) Listener.Enable(source);
        Trace.Listeners.Add(new StageListener());
        Sampler = new Timer(_ => Sample(), null, 0, 250);
        Mark("profile-start");
    }

    public static void Write(object value)
    {
        lock (Gate) Output?.WriteLine(JsonSerializer.Serialize(new { elapsedMs = Clock.Elapsed.TotalMilliseconds, value }));
    }
    public static void Mark(string stage) { Sample(); Write(new { kind = "stage", stage }); }
    private sealed class StageListener : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message?.StartsWith("RELOADED_PROFILE ", StringComparison.Ordinal) == true) Mark(message);
        }
    }
    private void Enable(EventSource source)
    {
        // HTTP activity IDs flow through async work only with the TPL activity-flow keyword enabled.
        if (source.Name == "System.Threading.Tasks.TplEventSource") EnableEvents(source, EventLevel.Informational, (EventKeywords)0x80);
        if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational, EventKeywords.All);
    }
    protected override void OnEventSourceCreated(EventSource source) { if (Ready) Enable(source); }
    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventSource.Name != "System.Net.Http") return;
        try
        {
            if (e.EventId == 1)
            {
                var host = e.Payload![1]?.ToString() ?? "";
                var target = e.Payload[3]?.ToString() ?? "";
                var path = target.Split('?')[0];
                // Distinguish legitimate different searches without storing query contents.
                var queryHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(target)));
                var key = host + path + ":" + queryHash;
                Requests[e.ActivityId] = key;
                var active = Interlocked.Increment(ref Active);
                var count = Interlocked.Increment(ref Count);
                int repeat;
                lock (Gate) { Repeats.TryGetValue(key, out repeat); Repeats[key] = ++repeat; }
                // Stop normal client work when the observation budget is exceeded; no load generation.
                if (count > 150 || repeat > 4) StopRequested = true;
                Write(new { kind = "http-start", activity = e.ActivityId, host, path, queryHash, active, count, repeat });
            }
            else if (e.EventId == 2)
            {
                Requests.TryRemove(e.ActivityId, out var key);
                var status = Convert.ToInt32(e.Payload![0]);
                if (status == 429) StopRequested = true;
                Write(new { kind = "http-stop", activity = e.ActivityId, key, status, active = Interlocked.Decrement(ref Active) });
            }
            else if (e.EventId is 6 or 7 or 12)
                Write(new { kind = "http-wire", eventId = e.EventId, activity = e.ActivityId, payload = e.Payload });
            else if (e.EventId == 3)
                Write(new { kind = "http-failed", activity = e.ActivityId }); // Do not log exception text/query strings.
            else if (e.EventId == 16)
                Write(new { kind = "http-redirect", activity = e.ActivityId });
        }
        catch { StopRequested = true; }
    }
    private static void Sample()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var memory = GC.GetGCMemoryInfo();
            Write(new { kind = "resource", cpuMs = process.TotalProcessorTime.TotalMilliseconds,
                workingSetBytes = process.WorkingSet64, privateBytes = process.PrivateMemorySize64,
                allocatedBytes = GC.GetTotalAllocatedBytes(false), heapBytes = GC.GetTotalMemory(false),
                gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2),
                gcPausePercent = memory.PauseTimePercentage, threadPoolThreads = ThreadPool.ThreadCount,
                pendingWork = ThreadPool.PendingWorkItemCount });
        }
        catch { }
    }
}
