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

The checked-in baselines are `baseline-linux.json` and `baseline-windows-winboat.json`. Future runs should write to `artifacts/performance/`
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

The Windows host below now supplies real plain/export fixture DLLs and Launcher.Lib view-model
scenarios. Bootstrapper/EntryPoint, first paint, real game assets and long initialization remain
separate tests. The existing general test environment writes the real Reloaded config path;
do not reuse it in a live user profile.

Before reboot, Docker failed to initialize NAT rules. After reboot, Docker and WinBoat recovered and
the Windows baseline ran through authenticated RemoteApp sessions. The default Wine prefix contains
Desktop runtime 10.0.15, but was not used or changed by this harness.

## WinBoat runners

`source/Reloaded.Mod.Performance.Windows` is a test host, outside the shipping solution. It runs
`new Loader().LoadForCurrentProcess()` with real plain/export fixtures (20% exports), and constructs
ApplicationViewModel/ConfigureModsViewModel with their real collection subscribers. Managed fixtures
have no-op Start methods whose completion is checked; they do not represent real game asset work.
Loader timing includes construction and app discovery, but excludes bootstrapper, EntryPoint hooks,
and injection. Application DLLs are Release IL builds; the shipping loader's ReadyToRun publish is
not reproduced by this test-host publish, so these are not shipping-startup timings. Separate cached/fresh cases control CanUnload/HasExports config metadata.

The launcher console host uses an inline synchronization context on its main MTA thread and a stub process watcher. Its initial
process enumeration and real view models still execute. It measures synchronous library work, not
WPF layout, dispatcher latency or first paint. Fresh processes contain all watchers and timers.
`launcher-refresh` records both collection notifications and view-model rebuilds.

Publish the private Windows runtimes from `source` in the required memory-capped scopes:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet publish Reloaded.Mod.Performance/Reloaded.Mod.Performance.csproj -c Release -r win-x64 --self-contained true -p:EnableWindowsTargeting=true -p:Platform=x64 -p:GeneratePackageOnBuild=false -o ../artifacts/performance/winboat-transfer/portable
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet build Reloaded.Mod.Performance.Windows/Reloaded.Mod.Performance.Windows.csproj -c Release -p:EnableWindowsTargeting=true -p:Platform=x64 -p:GeneratePackageOnBuild=false
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet publish Reloaded.Mod.Performance.Windows/Reloaded.Mod.Performance.Windows.csproj -c Release -r win-x64 --self-contained true -p:EnableWindowsTargeting=true -p:Platform=x64 -p:GeneratePackageOnBuild=false -p:BuildProjectReferences=false -o ../artifacts/performance/winboat-transfer/windows
```

The separate build before publish preserves the loader's existing x64-to-x86 post-build contract;
rebuilding its project references during a win-x64 publish would propagate that RID to its x86 build.
No shipping project files or installed Windows runtimes are changed.

From the repository root:

```sh
python3 tools/performance/prepare-winboat.py --smoke
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/winboat-transfer --script run-windows.ps1 --completion smoke.json --timeout 300
python3 tools/performance/prepare-winboat.py
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/winboat-transfer --script run-windows.ps1 --completion baseline.json --timeout 900
```

Prerequisites: the owner's local WinBoat VM on RDP port 47300, xfreerdp3, xvfb-run, and Python PyYAML.
The wrapper reads WinBoat's existing credentials without printing them, passes them through stdin,
uses NTLM for this local connection, and redirects only the test artifact folder. It disconnects only
its own RDP client; it does not log off the Windows account. Completion filenames must be unused;
archive prior results before rerunning. The bundle hash and harness source hashes are saved.

The guest copies the bundle to an owned temporary NTFS folder before measuring. The Windows host
refuses to run if the account already has a Reloaded profile. Each sample creates a marked profile
and deletes only that owned profile afterward; the driver also verifies absence before and after.
Guest test memory is bounded by WinBoat's existing 4G allocation. It leaves existing VM data alone.
The 512-probe mapping diagnostic records handle counts before polling, after polling and after
finalization; its forced collections are diagnostic-only and outside all performance samples.
