using Reloaded.Mod.Interfaces.Internal;

namespace PerfFixture.Slow;

public sealed class Mod : IModV1
{
    public Action Disposing { get; } = () => { };
    public void Start(IModLoaderV1 loader)
    {
        var root = Environment.GetEnvironmentVariable("RELOADED_PERF_SLOW_ROOT")
                   ?? throw new InvalidOperationException("This fixture requires a test output directory.");
        File.WriteAllText(Path.Combine(root, "slow-start.txt"), Environment.TickCount64.ToString());
        Thread.Sleep(32_000);
        File.WriteAllText(Path.Combine(root, "slow-complete.txt"), Environment.TickCount64.ToString());
    }
    public void Suspend() { }
    public void Resume() { }
    public void Unload() { }
    public bool CanUnload() => false;
    public bool CanSuspend() => false;
}
