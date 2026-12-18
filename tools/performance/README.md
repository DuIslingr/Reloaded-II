# Phase 0 performance harness

This is an assessment harness, outside the shipping solution. It references production Loader.IO and
DependencyInstaller. It does not change their target frameworks. The host uses net11.0 (the
runtime this repository now targets); report the actual runtime when comparing with net9 Windows.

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

The portable harness can be built/run on Windows with .NET 11 and Python. On this owner's machine,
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

## Remaining native Windows tests

`Reloaded.Mod.Performance.EndToEnd` invokes the production `ApplicationLauncher` against a uniquely
named copy of the repository's `HelloWorld64.exe`. It uses the official 1.31.0 bootstrapper/loader,
the official Hooks mod 1.16.3, and a fixture whose Start sleeps for 32 seconds. The driver's error
callback acknowledges the timeout dialog automatically. Its thread-state observations distinguish
a sampled resume from an exit before completion; a short-lived target can exit between polls.
`nativeOutput` records the fixture's stdout separately from the driver's result line. This is a
synthetic correctness test, not a game or a real asset-loading benchmark.

`Reloaded.Mod.Performance.UiProbe` is an optional DOTNET_STARTUP_HOOKS observer for the official WPF
launcher. It records process-start-to-ContentRendered, the Base page's completed entry animation
followed by ContextIdle, and
WPF visual captures with their actual DPI. These are instrumented WPF milestones, not a physical
display scanout measurement. Capturing the first window happens after its render timestamp and can
affect later milestones. Each UI case is a single observation, not a five-sample benchmark.

The guest has no system-wide .NET/VC installation. Tests use a private .NET 9.0.23 Core/Desktop layout
and app-local VC DLLs. The untouched launcher detects missing installed prerequisites. A run prepared
with `--dismiss-prerequisites` records the warning, captures it, then closes it through its normal
close action. It never presses Download. Those results describe startup with an acknowledged warning,
not startup with all system prerequisites installed. `unreachable-proxy` sets HTTP(S)_PROXY to local
port 9; it does not disconnect the VM or prove every network API honors the proxy.

The remaining-test preparer bundles these pre-staged inputs under `artifacts/performance/windows-remaining`:

| Directory | Input |
|---|---|
| windows-fd, end-to-end-fd | Framework-dependent net9 Windows test-host publishes |
| loader-il-shipping, loader-r2r | Matched full loader publishes with the same RobustILLink settings |
| official/release | Official Reloaded-II 1.31.0 Release.zip, extracted |
| hooks | Official Reloaded.SharedLib.Hooks 1.16.3 mod, extracted |
| dotnet | Private win-x64 .NET Core/Desktop 9.0.23 layout, hostfxr and dotnet.exe |
| app-local-vc | VC x64 runtime DLLs extracted from Microsoft's redistributable |

Build the UI probe as Release x64. Publish the loader variants with `Platform=AnyCPU` and
`PlatformTarget=x64`, `-r win-x64 --self-contained false`, changing only `PublishReadyToRun=true/false`.
This avoids the loader's existing x64 post-build target forwarding a win-x64 RID into its x86 build.
Keep both complete publish directories; overlaying only the main DLL would compare different trimming
and dependency states. The official loader and the R2R variant have a nonzero managed native header
with the RTR signature; the IL variant does not. The fixture DLLs remain IL in both cases.

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/prepare-windows-remaining.py --smoke
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/windows-remaining --script run-windows-remaining.ps1 --completion remaining-smoke.json --timeout 420
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/prepare-windows-remaining.py --dismiss-prerequisites
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/windows-remaining --script run-windows-remaining.ps1 --completion remaining-full.json --timeout 1500
```

The full R2R comparison uses metadata fixtures at 50/200/500 mods, assets/cached/fresh loader cases,
five fresh child processes per variant plus one discarded child, and alternating variant order.
It measures Loader.LoadForCurrentProcess in the host, not injected EntryPoint or mod asset processing.
`success` means the driver completed; check `timeoutCliffObserved`, `allMainPagesReached`, and each
individual result as well. The script backs up/restores the launcher's three HKCU association keys
and RELOADEDIIMODS, and removes only its marked profiles, scratch tree and owned target processes.

Use `--modes ui --completion ui-corrected96.json` to run only the GUI matrix. The raw initial full run's
`mainPageContextIdle` event was a premature model-notification milestone; it could still show the splash.
The corrected `basePageReady` event follows the actual BasePage entry-animation completion. The
checked-in `baseline-windows-ui.json` supersedes those initial UI readiness fields.

For a scoped outbound-blocking case, set `networks` to `["blocked-outbound"]` in the prepared options.
The runner requires enabled firewall profiles, creates a uniquely named outbound rule for the temporary
official launcher executable, verifies it in ActiveStore using typed Enabled/Action queries, and removes
that exact rule in finally. This exercises process-specific blocking, not a disconnected VM adapter.
See Microsoft's [Get-NetFirewallRule documentation](https://learn.microsoft.com/en-us/powershell/module/netsecurity/get-netfirewallrule)
for the ActiveStore and query filters. The driver reports rule removal separately from GUI success.

## Existing Windows unit tests

The unit runner stages `source/Output/Tests`, Microsoft's TestPlatform 17.11.1 NuGet distribution,
the private runtime above, and app-local VC DLLs. Build the existing tests with the task-local output
property below; otherwise the Server mod's unset RELOADEDIIMODS property points at a filesystem root.
Run this build from `source`:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet build Reloaded.Mod.Loader.Tests/Reloaded.Mod.Loader.Tests.csproj -c Release -p:EnableWindowsTargeting=true -p:Platform=AnyCPU -p:PlatformTarget=x64 -p:GeneratePackageOnBuild=false -p:RELOADEDIIMODS=/home/duislingr/Github/Reloaded-II/artifacts/performance/windows-unitmods
```

From the repository root:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/prepare-windows-unit.py
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/windows-unit --script run-windows-unit.ps1 --completion unit-results.json --timeout 600
```

It selects the existing loader/IO/native-configuration tests and three local updater tests. Remote
provider/download/publish tests are excluded. Each group runs in a fresh VSTest process and saves
its TRX and console log. `unit-options.json` can select narrower named filters and an unused completion
filename for a rerun. The checked-in `baseline-windows-unit.json` retains the initial failure as well
as three isolated reruns; the passing reruns do not erase the combined-run failure.
**Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.

Run guest suites sequentially: they use the same temporary profile location. The RDP wrapper's
`--desktop-scale 150` option requests session scaling without editing DPI registry settings; always
read the observed WPF DPI before claiming that a scaling test succeeded.

## Persona 3 Reload / Femc integration

`baseline-p3r-femc.json` records the owned-game smoke tests and pinned Femc PR #448
build. These single trials locate a menu compatibility failure; they are not
statistical startup benchmarks. The PR build reached the actual main menu with
`EnableTitleMenu=true`, restoring the pink highlight. Its wider gameplay changes
were not assessed: Femc is a workload for loader stress, and further mod gameplay
or UI validation is outside this project's scope.

Extract existing loader timings without modifying the game or loader:

```sh
python tools/performance/summarize-p3r.py --root /absolute/path/to/owned-root --trial existing-trial-name --output loader-summary.json
```

The extractor matches one UTC log filename within 30 seconds of the trial launch
and before the next recorded launch,
requires completed initialization and unique loaded mod IDs, and emits mod IDs,
timers and a log hash without raw paths. It separates the Hooks preparation timer
from the main loading region. The region's remaining time includes final mod
callbacks and is not attributed to loader overhead. Asynchronous timers overlap;
do not sum them. The recorded total excludes CLR startup and the forced GC after
initialization. See the JSON's interpretation notes before comparing workloads.

`run-p3r.py` launches an already staged, independent game/prefix/Reloaded installation
through Steam Linux Runtime 4 and CachyOS Proton. It requires an explicit owned-root
marker, an unused trial name, and a signed-in Steam account. It does not stage game
files or download packages. Account selection stays in memory and is excluded from
the launch record. Run only one trial at a time; stop only its specific owned scope
before changing binaries or settings. Example, using an existing staged root:

```sh
systemd-run --user --scope --unit=reloaded-p3r-owned-trial -p MemoryMax=8G -p MemorySwapMax=2G python tools/performance/run-p3r.py --root /absolute/path/to/owned-root --mode femc --trial unused-trial-name
```

The root contains separate `game`, `compat` and `reloaded` directories and a
`.reloaded-p3r-owned` marker. The runner sets Windows .NET roots and the normal
Steam/Proton app context, disables verbose tracing, and records nonprivate launch
metadata. Its builtin-DXGI option is diagnostic: it caused a separate renderer
crash in this setup. Default graphics were restored for successful trials.

For a PR build, inspect its build/deployment targets and direct output into an
artifact directory, preserve the canonical `p3rpc.femc` ID, back up replaced files
outside `Mods`, and clear or replace the configured R2R paths so the release DLL
cannot silently override the test IL. The recorded PR test used Release IL and
stable 2.7.0 assets; it did not deploy all source-repository assets. Copied saves,
Steam metadata, raw logs/dumps and packages stay under ignored artifacts. Associate
crashes by trial start time because copied prefixes can contain older reports.

### Loader startup attribution

`baseline-p3r-loader-profile.json` records five diagnostic startup captures with
stage, callback, assembly-load and GC observations. The complete diagnostic
publish and raw traces stay in ignored artifacts. Production source is unchanged.

Prepare a new source snapshot, then publish its loader with the same trimming and
ReadyToRun settings used for these captures:

```sh
python tools/performance/prepare-p3r-profile.py --destination /absolute/path/to/unused-build
cd /absolute/path/to/unused-build
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet publish source/Reloaded.Mod.Loader/Reloaded.Mod.Loader.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -p:Platform=AnyCPU -p:PlatformTarget=x64 -p:GeneratePackageOnBuild=false -p:PublishReadyToRun=true -o publish
```

Copy that **complete publish** into an unused directory inside the owned game
test root, such as `diagnostic-loader64`. Stop only an existing test scope using
that prefix before starting a capture. From the original repository root:

```sh
python tools/performance/profile-p3r.py --root /absolute/path/to/owned-root --loader-directory /absolute/path/to/owned-root/diagnostic-loader64 --trial unused-profile-trial
python tools/performance/summarize-p3r.py --root /absolute/path/to/owned-root --trial unused-profile-trial --output profile-summary.json
```

The driver refuses a prefix with live processes, temporarily selects the diagnostic
loader in the owned profile, runs within the 8 GiB/2 GiB scope, captures until the
completed trace appears, stops its own scope and restores the previous loader
path in `finally`. It times out after 60 s. It does not restore the whole profile,
which would discard unrelated changes. The ordinary launcher helper still selects
the requested workload's enabled mods.

Probes preserve callback order and exception propagation but add measurement
overhead. Allocation/GC counters include concurrent managed work; callbacks can
wait for asynchronous work. Nested spans overlap. The trace distinguishes the
initialized signal from the following collections and excludes bootstrapper/CLR
startup and final trace serialization. Host sampling covers the whole game and
scope, not loader-only resource costs.

Final log lines can be missing if a scope is stopped before the normal 250 ms
logger flush. The driver now leaves 1.2 s after trace completion before shutdown,
outside the resource window. The extractor accepts a completed diagnostic trace
when those lines are missing, labels timing sources and preserves the absence of
the ordinary total. It never treats a partial log alone as successful completion.

## Phase 1.1 readiness regression tests

See [READINESS.md](READINESS.md) for the compatible status layout, cancellation
policy, build/run commands and validation limits. [baseline-readiness.json](baseline-readiness.json)
records the final 12-case native matrix, 15 new Windows unit tests, the broader
suite's failures and isolated follow-ups, and the Linux/P3R baseline reruns.
The original Phase 0 files remain the before measurements.

## F04 runtime-installer reliability

[baseline-runtime-install.json](baseline-runtime-install.json) records the final
28-case suite on Linux and native Windows, source/binary hashes, cleanup inventory,
and the 225-sample Linux baseline rerun. The empty-workload public API now accepts
null progress/status callbacks. No public signature or shipping target framework
changed.

The installer downloads serially while a second worker installs completed files,
with a bounded queue. Both workers are awaited before returning or cleaning up.
HTTP errors, truncated declared lengths, download timeouts, process-start failures
and unsuccessful installer exits propagate to the caller. Downloads use HTTP(S)
or file URLs and a 30-minute per-file budget including the response body;
[`ResponseHeadersRead`](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpcompletionoption)
alone does not bound body reads. Unknown-length downloads report completion
without dividing by an absent size. Overall progress weights downloads 80% and
installations 20% and reaches completion after all installations succeed.

Each invocation owns only its `reloaded-runtimes-<GUID>` child directory below the
caller-supplied download directory. Cleanup is best effort after both workers stop;
unrelated caller files are preserved. Cancellation stops pending work and downloads.
A started installer is allowed to exit before cancellation returns, to avoid
abandoning an installer changing system state. Installer success codes are 0, 1641
and 3010 ([Windows Installer meanings](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes));
the latter two can require a reboot. This method does not implement rollback or
post-reboot runtime verification. Dependency discovery checks cancellation before
and after its existing work; it is not cancellable in flight.

The isolated test project references only DependencyInstaller. It uses controlled
HTTP handlers, actual loopback TCP/HTTP, and a harmless marked-directory child
fixture. An internal process factory substitutes that child and disables elevation
in tests. No actual .NET/VC installer, global runtime installation, updater package
replacement, UAC interaction or reboot occurs. Production still uses `runas`.
The launcher error-handler/retry changes were build-checked, not exercised through
a real self-update. The earlier watcher/loopback regression failures remain recorded
in [READINESS.md](READINESS.md); these isolated passes do not establish a clean full
launcher suite. x86 execution and external updater rollback remain separate work.

From the repository root on this host:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet build source/Reloaded.Mod.Performance.Fixtures/Installer/Installer.csproj -c Release -o artifacts/performance/runtime-install/worker
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G env DOTNET_ROLL_FORWARD=Major RELOADED_INSTALLER_FIXTURE="$PWD/artifacts/performance/runtime-install/worker/Installer.dll" RELOADED_INSTALLER_DOTNET=/usr/bin/dotnet dotnet test source/Reloaded.Mod.Installer.DependencyInstaller.Tests/Reloaded.Mod.Installer.DependencyInstaller.Tests.csproj -c Release --logger 'trx;LogFileName=linux-tests-final.trx' --results-directory artifacts/performance/runtime-install
```

The test/worker targets net9.0; this host explicitly rolls forward to its installed
.NET 10.0.14. For Windows, first stage the private .NET 9.0.23 host and TestPlatform
17.11.1 described in the existing Windows test setup above. The bundle helper reuses
`artifacts/performance/windows-remaining/{dotnet,test-platform}`; it does not install
runtimes. Then:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/prepare-runtime-install-tests.py --completion windows-tests-final.json
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/runtime-install --script run-windows-runtime-install.ps1 --completion windows-tests-final.json --timeout 300
```

The authenticated RDP runner writes TRX/logs and completion JSON to the shared
artifact directory. Guest tests run within WinBoat's existing 4 GiB allocation;
the driver bounds VSTest to 180 seconds and removes owned scratch/processes.
Use a short guest scratch prefix: the first attempt stopped before tests because
legacy `Expand-Archive` exceeded its path limit with a longer prefix.
Rebuild `Reloaded.Mod.Performance` and rerun `run.py` as above for the baseline
probe; the pre-fix null probe is retained in `baseline-linux.json`.

## Phase 1.4 bounded IO and fail-fast JSON

[baseline-bounded-io.json](baseline-bounded-io.json) records the final Linux and
WinBoat results for both shipping IO targets (`net7.0` and `net5.0`), hashes,
corrected harness failures, and the 225-sample baseline rerun. The test host runs
on .NET 10.0.14 on Linux (explicit major roll-forward) and private .NET 9.0.23 on
Windows. This tests both compiled serialization branches, not those old runtimes.
No shipping framework/package versions or config schemas changed.

`IOEx.OpenFile[Async]` and `MoveFile[Async]` retry only sharing/lock conflicts.
The budget is one second per call, with 16/32/64/128 ms waits capped by the
remaining budget. Windows HRESULTs `0x80070020`/`0x80070021` identify the allowed
conflicts; Unix `FileShare.None` exposes Linux errno 11 or macOS errno 35.
See [Microsoft's IO error guidance](https://learn.microsoft.com/en-us/dotnet/standard/io/handling-io-errors)
and the [runtime's Unix file-open implementation](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/Microsoft/Win32/SafeHandles/SafeFileHandle.Unix.cs).
The raw Unix codes are recognized only on their respective OS. macOS was not tested.
This bounds retries; it cannot interrupt an individual OS call on a hung network
filesystem. Cancellation is checked before attempts and interrupts retry waits.
Cancellation throws, rather than returning a null stream or apparent move success.

Missing files/directories, access denied, invalid paths, existing-file creation
errors and other permanent errors propagate immediately. The single-attempt
`TryOpenOrCreateFileStream`/`TryMoveFile` return null/false only for sharing/lock
conflicts; permanent errors and cancellation propagate. `CheckFileAccess` keeps
its boolean result for expected IO/access failures. In native Windows tests, an
open destination's replacement returned access denied, so it fails immediately.
Locked-source moves exercised actual retry, timeout, cancellation and release.

Config readers deserialize once. Invalid JSON, incompatible JSON types and a null
document throw `JsonException` with the file path and original exception; no blind
parse backoffs remain. Generated and reflection serialization and sanitization
remain supported. `FromPath[Async]OrDefault` supplies a sanitized default only for
missing files/directories; access errors propagate. Additive cancellation overloads
preserve existing binary signatures. Config discovery checks cancellation during
directory traversal and file reads and throws instead of returning a partial list.
Recursive calls now also retain the requested `recurseOnFound` policy on Unix.

Tolerant discovery still skips an unreadable config while keeping valid configs.
`ConfigReadDiagnostics.ReadFailed` supplies its path/error on the reading thread,
and observer failures cannot discard valid results. The loader entry point routes
these diagnostics to its logger; the launcher posts them to its existing error UI,
once per path per launcher session. Those UI/logging subscriptions were build-checked;
the final suite tests diagnostic delivery and observer isolation, not rendered dialogs.
Unexpected programmer exceptions are no longer silently swallowed by `TryReadConfiguration`.

Writes retain a closed temporary file in the destination directory followed by an
overwriting move. There is no delete/copy replacement sequence. `CreateNew` avoids
overwriting a colliding temp name; cleanup only attempts deletion after this call
created the file. Failure/cancellation cleans up best effort and propagates. Tests
verify original-file preservation on serialization failure, denied replacement,
move cancellation, and cancellation after temporary-file creation. Cancellation
cannot undo a rename already committed by the OS. This is not a new crash-durability,
cross-volume atomicity, ACL preservation or network-filesystem guarantee; see
[File.Move semantics](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move).

The final suite passed 35 portable cases per target on Linux (four Windows-only
theories explicitly skipped), and 43/43 per target on Windows with no skips.
Both guest suites used local owned NTFS scratch and left no owned processes/test
directories; the entire scratch tree was removed. Existing combined watcher/loopback
regression failures from [READINESS.md](READINESS.md) remain separate unresolved work.
**Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.

To reproduce from the repository root, build/test and stage each target separately:

```sh
for io_variant in net7 net5; do
  systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G env DOTNET_ROLL_FORWARD=Major dotnet test source/Reloaded.Mod.Loader.IO.Tests/Reloaded.Mod.Loader.IO.Tests.csproj -c Release -p:GeneratePackageOnBuild=false -p:IOTestTargetFramework="${io_variant}.0" --logger "trx;LogFileName=linux-${io_variant}.trx" --results-directory artifacts/performance/bounded-io
  mkdir -p "artifacts/performance/bounded-io/tests-${io_variant}"
  cp -a source/Reloaded.Mod.Loader.IO.Tests/bin/Release/net9.0/. "artifacts/performance/bounded-io/tests-${io_variant}/"
done
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/prepare-bounded-io-tests.py --completion windows-tests-new.json
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python3 tools/performance/winboat.py --share artifacts/performance/bounded-io --script run-windows-bounded-io.ps1 --completion windows-tests-new.json --timeout 450
```

The legacy test-host variant explicitly references the shipping net5 library's
existing System.Text.Json 10.0.0 dependency. The bundle reuses the private Windows
runtime/TestPlatform staged for earlier tests; no global runtime is installed.
Use an unused completion filename. Guest VSTest has a 180-second bound per target.
Rebuild the baseline harness and run `run.py` using the initial commands above.
Its missing-open probe now records expected `FileNotFoundException` normally;
the pre-fix DLL still exceeds the driver's two-second bound. The original baselines
remain untouched. After the fix, malformed scans no longer pay the six backoff waits;
the baseline is not a full game-startup or filesystem-throughput benchmark.

## Phase 1.7 metadata equality

`30d82f4b` fixes unchanged parsed PluginData comparing unequal. JSON object keys are
ordinal and order-independent, arrays remain ordered, and numeric tokens are compared
without rounding arbitrary-precision values. Ambiguous duplicate object keys are treated
conservatively as changed. Arbitrary runtime objects retain `object.Equals`; equality
does not invoke their serializers/getters. Other config properties and JSON schemas are
unchanged. Tests verify content changes, hashing and retained collection instances.

[baseline-metadata-equality.json](baseline-metadata-equality.json) records final suites
for both IO targets (Linux 52 passed plus four Windows-only theory skips each; Windows
60/60 each), 225 Linux measurements and 15 final native launcher-refresh samples. The
zero-event expectations in both baseline drivers now apply to metadata too. Changes
to actual config content still raise events; batching those changes is separate work.

An attempted full Windows matrix and an overlapping unit run were interrupted by a
second RemoteApp connection remapping the redirected drive. They are not counted as
passing full runs. Recovery checked owned scratch archive hashes and confirmed absent
profiles/processes/scratch. Final suites and focused benchmarks were rerun serially.
`winboat.py` now holds an exclusive per-VM host lease for the entire RDP run. Never
start another Windows client while a manual/older client is still doing test work.

`prepare-bounded-io-tests.py --share <artifact-folder>` reuses the isolated IO runner
for later changes; stage `tests-net7` and `tests-net5` as in the preceding section.
Set the options completion filename before connecting, and pass that same name to
`winboat.py`. The Windows macro runner also accepts `windowsCases` in options JSON;
`["launcher-refresh"]`, metadata-only profiles and `includePortable=false` reproduce
the focused rescan-plus-real-subscriber comparison. No WPF rendering is measured.

## Phase 1.7 config snapshots and IO coordination

`d6d728b7` closes config input files before user deserialization/sanitization and
coordinates byte reads with atomic commits using bounded per-path leases. Async reads
buffer bytes for that purpose. Lease waits are capped at one second, cancellation
propagates, and idle entries are removed after holders/waiters release. Different
files can proceed independently. The existing native sharing retry budget is separate;
individual hung OS calls still cannot be interrupted. This avoids the reproduced
Windows [MoveFile overwrite/open-destination behavior](https://github.com/dotnet/runtime/issues/114230)
without deleting the original file before replacement or retrying all access errors.

`1168e621` applies catalog membership and path/folder/ID indexes together on the owning
synchronization context. Retained equal tuples keep their identity/order; edited
snapshots use one Reset in the default BatchObservableCollection. The public property
types remain compatible; a caller-supplied plain ObservableCollection keeps legacy
reconciliation. Public collections/indexes are owner-context APIs. `GetSnapshot()`
copies stable membership under the state lock for background consumers; config objects
remain mutable. A service is initialized once and implements IDisposable; stop it before
disposing its owner context. Posted callbacks become no-ops on disposal. Constructors
publish missing user configs in the explicitly supplied root before returning.

[baseline-config-snapshots.json](baseline-config-snapshots.json) records 63 portable
Linux cases plus four Windows-only skipped theories per target, 71/71 native Windows
cases per target, 225 Linux measurements, and 30 native refresh samples. The edited
case deliberately makes the in-memory fixture stale before timing the disk refresh;
it verifies one complete publication and one real subscriber rebuild without file
watcher traffic from setup writes. `windowsCases` can select both `launcher-refresh`
and `launcher-refresh-edited`. All native cases used owned scratch/profile data.
Existing loader/IO, updater and combined groups passed 71/71, 3/3 and 74/74 this run;
their earlier failures remain part of the historical evidence. No rendered WPF
selection or first-paint claim follows from these tests.

The metadata-only upstream review branch is `codex/upstream-config-metadata-equality`
at `7f7e2fd9`, based directly on upstream master, with 17 independently passing tests.
It excludes assessment files and unrelated fork fixes. Integrated fork `master` is
not intended to be submitted as one upstream PR.


## Bulk config persistence

Build the portable host, then run `python3 tools/performance/measure-config-writes.py --output <artifact-path>` inside the required memory-capped scope. It writes owned metadata fixtures with 50/200/500 mods, measures actual atomic ModConfig/AppConfig/LoaderConfig persistence in five fresh processes per size, validates counts and removes the fixtures. Compare the same harness before and after; runtime plugin metadata compatibility remains required.


## Real installation exclusion previews

`Reloaded.Mod.Performance.Windows.exe preview-install <owned-copy>` runs the actual exclusion helper for each ModConfig, records per-mod timing/allocation and sorted excluded-set hashes, and never saves the input configs. The copy requires `.reloaded-real-preview-owned`. An optional third argument writes JSON into its parent artifact directory for Wine GUI-subsystem processes.

Build matched source snapshots with only the regex materialization change; publish each under `<share>/before-build/publish` and `after-build/publish`. Keep the owned input at `<share>/installation`, then use `prepare-real-install-preview.py --share <share> --completion <new-name>` and `winboat.py --share <share> --script run-real-install-preview.ps1 --completion <same-name> --timeout 900`. `run-wine-real-preview.py --prefix-root <existing-owned-game-root> --share <share> --output <unused-json>` repeats ten balanced samples under the same isolated Proton prefix with scoped resource sampling. All build/test commands require the repository memory-capped scope. Compare within a platform: redirected RDP filesystem access differs from Wine Z: access. Diagnostic hooks/traces and compatibility-validation runs are excluded from authoritative timings.
