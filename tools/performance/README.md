# Phase 0 performance harness

This is an assessment harness, outside the shipping solution. It references production Loader.IO and
DependencyInstaller. It does not change their target frameworks. The host uses net10.0 because that
runtime is installed here; report the actual runtime when comparing with net9 Windows.

From the repository root, build and run on this machine:

```sh
cd source
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet build Reloaded.Mod.Performance/Reloaded.Mod.Performance.csproj -c Release -p:EnableWindowsTargeting=true -p:Platform=x64 -p:GeneratePackageOnBuild=false
cd ..
python3 tools/performance/scan.py
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/run.py --smoke --output artifacts/performance/smoke.json
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/run.py --output artifacts/performance/before.json
```

The checked-in baseline is `baseline-linux.json`. Future runs should write to `artifacts/performance/`
rather than replacing it. Compare the same (mods, profile, case) rows on the same machine, runtime,
filesystem and fixture settings, using medians and observed min/max ranges. Do not attribute results
across Linux/Windows/Wine or different runtimes to a code change.

The Python runner needs Python 3.9+ and dotnet on PATH. Use `--dll` for another build output,
`--fixture-parent` to choose assessed storage, `--sizes 50 200 500`, `--samples 5` and `--profiles`
to restrict cases. Default fixture storage is the repository filesystem, not a RAM-backed /tmp.
It creates and removes one owned temporary directory; it never deletes user mod folders.
Each sample runs in a fresh child with a 30-second limit. XDG_CONFIG_HOME/APPDATA/LOCALAPPDATA are
redirected for child processes. The current scenarios pass explicit fixture config paths and do not
write the owner's Reloaded config.

## Workloads

| Case | Timed work | Setup excluded |
|---|---|---|
| discovery | ModConfig.GetAllMods | Fixture generation |
| double-discovery | GetAllMods then ApplicationConfig.GetAllMods discovery overload | Fixture generation |
| dependencies | GetDependencies over all enabled configs | Discovery/JSON |
| sort | SortMods | Discovery/JSON; output validation is also outside timing |
| app-list | Shared IO ApplicationConfig.GetAllMods with preloaded mods | Discovery/JSON |
| refresh | ModifyObservableCollection on separately parsed snapshots; event counter only | Both scans and initial collection |
| services | Three production config service constructors and their watchers | Fixture generation, loader/app config reads |
| runtime-enumeration | Copied enumeration/filter prefix of GetMissingDependencies | Registry, framework resolution, network and installation |

These are startup scenarios using Stopwatch, not BenchmarkDotNet microbenchmarks. A fresh process reclaims
watchers because current config services lack IDisposable. One discarded child per case warms filesystem
caches; it does not warm the measured children's JIT. No manual timed repetition or forced GC is used.
First-call JIT/type initialization may be included, depending on setup performed by each scenario.
Service callbacks use a synchronous context and have no WPF or application view-model subscribers.

Fixtures contain N valid mods with sparse dependency chains in groups of ten, one application and
pre-created user configs. Profiles:

- clean: empty PluginData.
- metadata: nested JSON PluginData, unchanged between snapshots.
- malformed: metadata plus one additional malformed ModConfig.json.
- large: metadata plus 256 asset files below every tenth valid mod and 2048 files in a loose tree.

Export-related config fields are mixed, but no DLLs are generated or loaded. This does not measure IExports,
assembly loading, real mod asset processing, Loader.LoadForCurrentProcess, or Launcher.Lib view models.
The large fixture intentionally covers both recognized mod trees and a loose tree; discovery should
stop below recognized mod configs while runtime-enumeration still walks all files.
The driver checks counts, valid dependency order and expected notification behavior and fails loudly
if those invariants change. A future refresh fix should intentionally update that expected behavior.

Two bounded reliability probes also run: a missing-file open is killed after two seconds, and an empty
runtime installation with null callbacks records whether it throws. No downloads/installers run.
Managed allocation is process-wide cumulative bytes, not retained memory or native memory.

## Windows follow-up

The portable harness can be built/run on Windows with .NET 10 and Python. On this owner's machine,
keep the required memory cap for host builds; bound guest tests with the VM's RAM allocation.
A native Windows VM baseline must identify its vCPU/RAM settings. Linux raw timings are not a Windows
performance prediction.

Full Phase 0.2 still requires an isolated loader host with plain/export fixture DLLs and an isolated
Launcher.Lib view-model scenario. The existing test environment writes the real Reloaded config path;
do not reuse it in a live user profile. Startup-to-first-paint needs separate launcher instrumentation.

WinBoat was unavailable during this assessment because Docker failed to initialize NAT rules.
After reboot, verify daemon/VM health before resuming. The default Wine prefix contains Desktop runtime
10.0.15, but was not used or changed by this harness.
