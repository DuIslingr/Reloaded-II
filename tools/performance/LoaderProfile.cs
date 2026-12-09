// Copied only into a diagnostic source snapshot by prepare-p3r-profile.py.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Reloaded.Mod.Loader;

internal static class LoaderProfile
{
    private static readonly string Output = System.Environment.GetEnvironmentVariable("RELOADED_PERF_LOADER_TRACE");
    private static readonly long Origin = Stopwatch.GetTimestamp();
    private static readonly ConcurrentQueue<object> Events = new();
    private static readonly ConcurrentDictionary<string, int> Assemblies = new();
    private static bool Enabled => !string.IsNullOrEmpty(Output);

    public static void Begin()
    {
        if (!Enabled) return;
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
            Assemblies.AddOrUpdate(e.LoadedAssembly.GetName().Name ?? "", 1, (_, n) => n + 1);
        Point("Initialize entered");
    }

    private readonly record struct Snapshot(long Ticks, long Allocated, long Heap, int Gen0, int Gen1, int Gen2)
    {
        public static Snapshot Take() => new(Stopwatch.GetTimestamp(), GC.GetTotalAllocatedBytes(false),
            GC.GetTotalMemory(false), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
    }

    public sealed class Span : IDisposable
    {
        private readonly string Name;
        private readonly string Owner;
        private readonly Snapshot Start;
        private readonly int Thread = System.Environment.CurrentManagedThreadId;
        private int Closed;
        public Span(string name, string owner)
        {
            Name = name;
            Owner = owner;
            if (Enabled) Start = Snapshot.Take();
        }
        public void Dispose()
        {
            if (!Enabled || Interlocked.Exchange(ref Closed, 1) != 0) return;
            var end = Snapshot.Take();
            Events.Enqueue(new { kind = "span", name = Name, owner = Owner,
                startedMs = Milliseconds(Start.Ticks - Origin), elapsedMs = Milliseconds(end.Ticks - Start.Ticks),
                allocatedBytes = end.Allocated - Start.Allocated, heapBeforeBytes = Start.Heap, heapAfterBytes = end.Heap,
                gen0 = end.Gen0 - Start.Gen0, gen1 = end.Gen1 - Start.Gen1, gen2 = end.Gen2 - Start.Gen2,
                startThread = Thread, endThread = System.Environment.CurrentManagedThreadId });
        }
    }

    public static Span Measure(string name, string owner = null) => new(name, owner);
    private static double Milliseconds(long ticks) => 1000.0 * ticks / Stopwatch.Frequency;
    public static void Point(string name)
    {
        if (!Enabled) return;
        var s = Snapshot.Take();
        Events.Enqueue(new { kind = "point", name, atMs = Milliseconds(s.Ticks - Origin),
            allocatedBytes = s.Allocated, heapBytes = s.Heap, gen0 = s.Gen0, gen1 = s.Gen1, gen2 = s.Gen2 });
    }

    public static void InitializedCallbacks(Action callbacks)
    {
        using var all = Measure("Initialized callbacks total");
        foreach (Action callback in callbacks.GetInvocationList())
        {
            var method = callback.Method;
            var owner = method.DeclaringType?.Assembly.GetName().Name + ":" +
                method.DeclaringType?.FullName + "." + method.Name;
            using var span = Measure("Initialized callback", owner);
            callback();
        }
    }

    public static void Flush()
    {
        if (!Enabled) return;
        // No per-span disk writes. Serialize only after initialization and its GC.
        var rows = Events.ToArray();
        var result = new { schema = 1, clock = "Stopwatch", frequency = Stopwatch.Frequency,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            events = rows, assemblyLoadsAfterBegin = Assemblies.OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value),
            caveats = new[] { "Diagnostic instrumentation adds overhead.",
                "Nested/parallel spans overlap; do not sum all spans.",
                "Allocation/GC counters are process-wide and allocation counters use approximate reads.",
                "Origin is managed Initialize entry, after bootstrapper/CoreCLR startup.",
                "Initialized callbacks are invoked individually in original multicast order; exceptions still stop invocation." } };
        File.WriteAllText(Output + ".tmp", JsonSerializer.Serialize(result));
        File.Move(Output + ".tmp", Output, true);
    }
}
