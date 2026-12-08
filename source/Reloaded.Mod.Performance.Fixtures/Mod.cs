using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace PerfFixture;

public interface IFixtureApi { }

public class Mod : IModV1
#if PERF_EXPORTS
    , IExports
#endif
{
    public Action Disposing { get; } = () => { };
    public bool Started { get; private set; }
    public void Start(IModLoaderV1 loader) => Started = true;
    public void Suspend() { }
    public void Resume() { }
    public void Unload() { }
    public bool CanUnload() => false;
    public bool CanSuspend() => false;
#if PERF_EXPORTS
    public Type[] GetTypes() => new[] { typeof(IFixtureApi) };
#endif
}
