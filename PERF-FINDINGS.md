# Phase 0 assessment: performance and reliability

Assessed 2026-12-08 against `458987f2` on branch `perf/phase-0-assessment`.
Production code is unchanged. Phase 0.1 is complete; Phase 0.2 has a reproducible Linux baseline,
but full loader, export-assembly and Launcher.Lib view-model/UI measurements remain pending.
This report reconciles the code-reading claims in `PLAN-linux-performance.md`; it does not establish
which issue caused the reported Femc or self-update incidents.

## Scan execution checklist

Used the analyzing-dotnet-performance skill, its critical reference and all six topic references,
plus the microbenchmarking and MSBuild skills for measurement design and harness project authoring.
Scanned all **381 C# source files** in Loader, Loader.IO, Launcher.Lib, Launcher and Loader.Update,
excluding bin/obj. Read and traced the startup/config/assembly/update paths behind the findings.
IPC and DependencyInstaller were inspected as adjacent startup dependencies, outside these recipe counts.

Reproduce with `python3 tools/performance/scan.py`; `--hits` prints locations.
Counts are **matching source lines**, including comments, not confirmed problems or runtime call counts.
All listed detection recipes ran, including zero-hit and inverse checks.

| Recipe | Hits |
|---|---:|
| IndexOf literal, no comparison | 0 |
| Substring | 9 |
| StartsWith/EndsWith literal, no comparison | 4 |
| Contains literal (receiver needs review) | 0 |
| StartsWith/EndsWith/Contains all | 55 |
| ToLower/ToUpper parameterless | 4 |
| Replace | 6 |
| Replace chain of three | 0 |
| params | 0 |
| All/Any | 16 |
| All/Any char predicate | 0 |
| new Dictionary/List | 91 |
| new List excluding static/readonly | 68 |
| new Dictionary excluding static/readonly | 19 |
| static readonly Dictionary | 1 |
| static readonly FrozenDictionary | 0 |
| StringComparer.CurrentCulture | 0 |
| Select/Where/OrderBy/GroupBy | 57 |
| Select/Where/Cast/Take/Aggregate | 53 |
| ToList/ToArray | 64 |
| RegexOptions.Compiled | 2 |
| GeneratedRegex | 0 |
| new Regex | 2 |
| unsealed class lexical candidates | 311 |
| sealed class | 1 |
| IEquatable | 0 |
| new HttpClient | 2 |
| new JsonSerializerOptions excluding static/readonly | 2 |
| JsonSerializer serialize/deserialize | 21 |
| async void excluding event text | 36 |
| async | 188 |
| await | 266 |
| ConfigureAwait(false) | 26 |
| Result/Wait/GetAwaiter().GetResult | 34 |
| ValueTask | 11 |
| Task.Run | 35 |
| SynchronizationContext.Send/Dispatcher.Invoke candidates | 7 |
| Thread.Sleep | 11 |
| GC.Collect/AddMemoryPressure | 9 |
| stackalloc | 2 |
| new byte/char buffer | 3 |
| string.Format | 7 |
| IndexOfAny | 0 |
| ContainsKey | 14 |
| TryGetValue | 29 |
| File.Exists | 42 |
| AllDirectories | 3 |
| GetTypes/Activator | 14 |
| plus-equals (type needs review) | 142 |
| static constructor | 3 |

Absence checks: 1 sealed versus 311 ordinary unsealed class declarations (1/312 within those
two lexical categories); inheritance, abstract/static classes and public compatibility prevent treating this
as a list of sealable classes. The one static readonly dictionary is the mutable IoC token map:
0/1 are FrozenDictionary candidates. There are 2 compiled versus 0 generated-regex sites, both
using runtime user patterns; 0/2 are direct source-generation candidates.
There are 26 ConfigureAwait(false) lines versus 266 await lines; these are not an eligibility ratio
because lines can contain multiple awaits and UI continuations need their context.

Manual critical-pattern checks: no demonstrated multiple consumption of a ValueTask or
stackalloc inside a loop. The two stackalloc sites are outside their own loops.
Task results read after Task.WhenAll (NuGet/GameBanana providers) are already completed; observable
Wait and semaphore/event Wait hits are not Task.Wait. The cached IConfig JSON options are a positive
counterexample to per-operation options allocation. No blanket LINQ, sealing, pooling or
ConfigureAwait changes are recommended from lexical counts.

## Findings

Severity is project-specific: critical = hang/incorrect launch, high = user-visible reliability or
repeated startup cost, medium = bounded or conditional cost needing Windows/profile confirmation,
low = deployment hypothesis. Startup identifies the calling path, not measured first-paint impact.

### Critical

#### F01. The launcher resumes after unsuccessful initialization
**Impact:** The injector catches a timed-out wait and returns, then Start resumes the game; loader errors can also be followed by an initialized flag.
**Files:** source/Reloaded.Mod.Launcher.Lib/Utility/ApplicationInjector.cs:68, source/Reloaded.Mod.Launcher.Lib/Utility/ApplicationInjector.cs:85, source/Reloaded.Mod.Launcher.Lib/Utility/ApplicationLauncher.cs:83, source/Reloaded.Mod.Loader/EntryPoint.cs:44, source/Reloaded.Mod.Loader/EntryPoint.cs:81.
**Fix:** Separate ready/failure/cancel/exit outcomes; wait beyond the notice threshold, expose progress and explicit cancel policy, and resume only under that policy.
**Startup:** Every injected launch. Source-confirmed; no >30-second game reproduction yet.
**Caveat:** An infinite wait alone is insufficient: SetupLoader catches failures, and the DRM-delay path intentionally defers mod loading. Preserve that behavior and version any shared status change compatibly with the bootstrapper.

#### F02. File open/move failures can retry forever (4 entry points)
**Impact:** Missing files, permissions and permanent IO errors can hang config loading or installation indefinitely.
**Files:** source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:54, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:77, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:94, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:116, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:150.
**Fix:** Bound retries to transient sharing errors; propagate permanent errors and cancellation rather than returning null or apparent success.
**Startup:** Config reads and writes; also updates. Missing-file OpenFile remained running at the two-second probe limit and was terminated by the harness. The other paths are source-confirmed.

### High

#### F03. Malformed configs incur six useless backoffs (2 readers)
**Impact:** One invalid JSON file adds 2016 ms of scheduled sleeps per scan, then ConfigReader silently drops it.
**Files:** source/Reloaded.Mod.Loader.IO/Config/IConfig.cs:53, source/Reloaded.Mod.Loader.IO/Config/IConfig.cs:102, source/Reloaded.Mod.Loader.IO/ConfigReader.cs:52.
**Fix:** Fail fast on JSON/schema errors, retry bounded transient IO only, and surface the offending path; propagate cancellation through scan/read.
**Startup:** Loader and launcher scans. Measured at approximately 2.03 seconds for one scan and 4.06 seconds for two across the tested sizes.

#### F04. Runtime installation can crash on the updater's null callbacks
**Impact:** OnApplySelfUpdate supplies null progress/status callbacks; the installer calls them directly, and it does not await its download producer or check installer exit codes.
**Files:** source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/ModLoaderUpdateDialogViewModel.cs:111, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:154, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:184, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:202, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:216.
**Fix:** Make optional callbacks null-safe, await both producer and consumer, propagate download/installer failures, and validate completion before continuing the update.
**Startup:** Conditional, when an update needs runtimes. An empty-workload call with the same null arguments reproduced NullReferenceException at line 202 without downloading or installing anything. The status-callback and producer/exit-code issues are source-confirmed, not exercised.
**Caveat:** This demonstrates a reachable failure mechanism, not the cause of every reported self-update failure. The external updater's replacement/rollback guarantees were not audited.

#### F05. Hooks discovery and application loading independently scan mods
**Impact:** The normal EntryPoint path parses installed mod configs twice; malformed-file penalties multiply.
**Files:** source/Reloaded.Mod.Loader/EntryPoint.cs:70, source/Reloaded.Mod.Loader/Loader.cs:115, source/Reloaded.Mod.Loader/Loader.cs:133, source/Reloaded.Mod.Loader.IO/Config/ApplicationConfig.cs:121.
**Fix:** Keep an initialization-scoped snapshot and pass it to both consumers; retain explicit invalidation for later runtime mod operations.
**Startup:** Normal loader initialization. The harness measures the two shared discovery calls, not EntryPoint.
**Caveat:** This is not unconditional traversal of asset trees: GetAllMods requests recurseOnFound:false and stops below a discovered mod. Unrecognized folder trees are still visited.

#### F06. Dependency resolution rebuilds the graph for every enabled mod
**Impact:** Dictionary/node construction repeats, edge lists reserve all-mod capacity, and SortMods repeatedly scans for an unvisited root.
**Files:** source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:325, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:345, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:371, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:437.
**Fix:** Build one ID-indexed graph per resolution, reserve actual dependency counts and visit roots once; preserve existing order/cycle/missing-dependency semantics.
**Startup:** Loader dependency resolution. At 500 mods the sparse fixture allocates 45.5 MB for GetDependencies alone, versus 0.49 MB at 50.
**Caveat:** ModConfig already overrides GetHashCode with ModId at line 496. Claude's expensive-hash claim is incorrect; deep equality remains relevant to equality-based collection operations.

#### F07. An unchanged metadata-bearing refresh generates 2N collection events
**Impact:** Independently parsed JSON PluginData compares unequal, so refresh adds N items and removes N; subscribed application/view-model handlers can rebuild repeatedly.
**Files:** source/Reloaded.Mod.Loader.IO/Structs/PathTuple.cs:36, source/Reloaded.Mod.Loader.IO/Utility/Collections.cs:17, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/ApplicationViewModel.cs:159, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Application/ConfigureModsViewModel.cs:115.
**Fix:** Reconcile by stable path/ID, update existing values and coalesce notifications/rebuilds while retaining change notification for edited fields.
**Startup:** Launcher startup refreshes and ongoing watcher/update activity. Measured 100/400/1000 events at 50/200/500 metadata mods, versus zero for unchanged empty-PluginData fixtures.
**Caveat:** Pure reconciliation takes only a few milliseconds here. The harness has no application view-model subscribers, so the UI rebuild cost is not included. Remove/search costs can become quadratic; the initial set differences themselves are hashed.

#### F08. Config services scan synchronously on the UI dispatcher
**Impact:** Setup schedules three service constructors at Send priority; dependency checks force further refreshes and background refreshes synchronously Send collection changes to the UI.
**Files:** source/Reloaded.Mod.Launcher.Lib/Setup.cs:31, source/Reloaded.Mod.Launcher.Lib/Setup.cs:264, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:93, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:114, source/Reloaded.Mod.Loader.IO/Services/ModConfigService.cs:40.
**Fix:** Separate background discovery/parsing from one UI publication; share the snapshot with dependency checks.
**Startup:** Launcher. Three real IO config services take 147 ms for 500 clean mods and 432 ms for the larger metadata/tree fixture on Linux.
**Caveat:** Merely moving the existing constructors to Task.Run is insufficient: synchronization-context ownership, dictionaries and watcher callbacks need an explicit threading contract.

#### F09. Runtime dependency discovery traverses excluded mod asset trees
**Impact:** Directory.GetFiles materializes every installed file before excluding Mods/Apps/User/etc.; filtering also allocates relative strings and Split arrays.
**Files:** source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:19, source/Reloaded.Mod.Launcher.Lib/Setup.cs:38.
**Fix:** Prune excluded roots before traversal, enumerate runtimeconfig files directly and preserve support for every supported runtime-bearing location.
**Startup:** Awaited launcher dependency check. The copied enumeration/filter prefix allocates 16.1 MB on the 500-mod larger fixture. Registry/runtime resolution and network time are excluded.

#### F10. Networking occurs behind synchronous UI/type-initialization boundaries
**Impact:** Update's field initializer tries up to seven synchronous URLs; the update dialog constructor blocks on release retrieval; package import synchronously waits for a download.
**Files:** source/Reloaded.Mod.Launcher.Lib/Update.cs:54, source/Reloaded.Mod.Launcher.Lib/Update.cs:350, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/ModLoaderUpdateDialogViewModel.cs:60, source/Reloaded.Mod.Launcher.Lib/Startup.cs:167.
**Fix:** Use cancellable asynchronous operations with bounded timeouts and async dialog initialization; let actual requests determine connectivity.
**Startup:** Launcher update/dependency work and conditional package-import/dialog paths. No offline/network timings collected; do not claim a demonstrated deadlock.

### Medium

#### F11. Export mods load twice and repeatedly scan types
**Impact:** The export path unloads its initial ALC and loads again; both calls obtain all types, while exports also use whole-assembly scans and linear type lookup.
**Files:** source/Reloaded.Mod.Loader/Mods/PluginManager.cs:234, source/Reloaded.Mod.Loader/Mods/PluginManager.cs:246, source/Reloaded.Mod.Loader/Mods/PluginManager.cs:274, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:90.
**Fix:** Investigate a single-load export design or cached type metadata, preserving type identity and unload semantics; cache discovered interface types rather than mutable instances.
**Startup:** Managed export mods, plus MakeInterfaces calls. Source-confirmed; actual export DLL timing pending.
**Caveat:** Collectibility is selected from HasExports/CanUnload. Its ReadyToRun effect is unverified here; do not change the policy on that assumption.

#### F12. Watchers start before configuration and lack a service disposal contract
**Impact:** Seven recursive watchers per service yield 21 for the three services, begin receiving events before handlers/properties are configured, and have no explicit service teardown.
**Files:** source/Reloaded.Mod.Loader.IO/Utility/FileSystemWatcherFactory.cs:22, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:36, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:62.
**Fix:** Configure and attach handlers before enabling; consolidate notifications and add deterministic disposal without breaking published service APIs.
**Startup:** Launcher and later service lifetimes. Counts/configuration order are confirmed; exact restart counts and Wine inotify costs are not measured.
**Caveat:** Benchmarks use a new process per service sample so watchers cannot accumulate across samples.

#### F13. Explicit collections pause initialization/configuration
**Impact:** EntryPoint requests extreme memory pressure and a blocking compacting full GC after setting readiness; configurator execution and mod unloading also force collections.
**Files:** source/Reloaded.Mod.Loader/EntryPoint.cs:47, source/Reloaded.Mod.Launcher.Lib/Commands/Mod/ConfigureModCommand.cs:39, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:25, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:43.
**Fix:** Profile pause duration, retained memory and unload behavior before replacing collection policy.
**Startup:** EntryPoint's return/ASI wait; other sites are interactive or unload-only.
**Caveat:** The launched process can observe initialized before these collections finish; ASI waits for Initialize to return. No measured pause or LOH churn claim.

#### F14. Steam setup joins a conditional full library scan
**Impact:** SetupHooks is joined before setup completes, and SteamHook can enumerate Steam manifests when dropping steam_appid.txt.
**Files:** source/Reloaded.Mod.Loader/EntryPoint.cs:93, source/Reloaded.Mod.Loader/EntryPoint.cs:105, source/Reloaded.Mod.Loader/Utilities/Steam/SteamHook.cs:26, source/Reloaded.Mod.Loader/Utilities/Steam/SteamHook.cs:69.
**Fix:** Measure this branch, identify the current game directly or defer unnecessary discovery while preserving hook installation timing.
**Startup:** Conditional Steam games only.
**Caveat:** The constructor returns before manifest scanning if no Steam API DLL is found. Claude's claim that every startup scans Steam libraries is too broad.

#### F15. Images and configurator inspection run on UI-bound paths
**Impact:** Mod previews decode full-size, PhotoSauce conversion allocates encoded/output buffers and blocks its caller through Task.Run.Result; CanExecute can load and inspect a mod DLL.
**Files:** source/Reloaded.Mod.Launcher/Converters/ModConfigToImageConverter.cs:27, source/Reloaded.Mod.Launcher/Misc/Imaging.cs:14, source/Reloaded.Mod.Launcher/Misc/Imaging.cs:30, source/Reloaded.Mod.Launcher/Converters/ObservablePackImageToBitmapConverter.cs:11, source/Reloaded.Mod.Launcher.Lib/Commands/Mod/ConfigureModCommand.cs:45.
**Fix:** Decode to display size, cache by file/version and requested size, and asynchronously publish frozen images/configuration availability.
**Startup:** First mod/app pages and pack views.
**Caveat:** PhotoSauce cannot run on the STA thread in this code's design; removing Task.Run alone is incorrect. LOH/peak-memory cost needs image-size measurements.

#### F16. Process and native/mapped handles are not deterministically released
**Impact:** Each successful Exists probe leaves its opened mapping for eventual finalization; process tracking repeatedly enumerates processes, and launch retains the CreateProcess process/thread handles.
**Files:** source/Reloaded.Mod.Loader.IPC/ReloadedMappedFile.cs:42, source/Reloaded.Mod.Launcher.Lib/Utility/ApplicationInstanceTracker.cs:53, source/Reloaded.Mod.Launcher.Lib/Utility/ApplicationInstanceTracker.cs:98, source/Reloaded.Mod.Launcher.Lib/Utility/ApplicationLauncher.cs:49, source/Reloaded.Mod.Loader/EntryPoint.cs:158.
**Fix:** Dispose temporary probes/processes/PE parsers, define retained-process ownership, and close native handles on every launch outcome using appropriate safe ownership.
**Startup:** Launch and launcher polling. No Windows handle-count run yet.
**Caveat:** MemoryMappedFile and BasicPeParser have finalization paths: this is nondeterministic retention, not proof that handles can never be reclaimed. Fold readiness-probe ownership into Phase 1.1.

#### F17. Three core config writers bypass existing generated serialization metadata
**Impact:** LoaderConfig, ApplicationConfig and ModConfig return supportsSerialize:false while source-gen contexts are available.
**Files:** source/Reloaded.Mod.Loader.IO/Config/LoaderConfig.cs:340, source/Reloaded.Mod.Loader.IO/Config/ApplicationConfig.cs:205, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:482, source/Reloaded.Mod.Loader.IO/Config/IConfig.cs:157.
**Fix:** Test generated serialization against existing JSON, arbitrary PluginData types, indentation and internal-getter properties before enabling it.
**Startup:** Startup/config updates, not ordinary generated deserialization.
**Caveat:** ModUserConfig and ModSet already return true, contrary to the plan's “all config writes” wording. Contexts already use the default generation mode; simply “enable serialization in the contexts” is not the whole fix.

#### F18. Web download retries do not truncate their previous output
**Impact:** A shorter successful response after a failed longer attempt can leave trailing bytes; response streams are also not explicitly disposed.
**Files:** source/Reloaded.Mod.Loader.Update/Providers/Web/WebDownloadablePackage.cs:119, source/Reloaded.Mod.Loader.Update/Providers/Web/WebDownloadablePackage.cs:120.
**Fix:** Recreate/truncate the output on each retry, dispose the response stream and reuse an owned HTTP client where appropriate.
**Startup:** Download/update-only. Source-confirmed risk; fault-injected download reproduction pending.
**Caveat:** This code already streams with GetStreamAsync; a recommendation to add ResponseHeadersRead to GetAsync would not address this site.

#### F19. Generic dispatcher result polling has no completion signal
**Impact:** A null-returning reference callback never finishes; value-type defaults can pass the null test before the posted callback executes.
**Files:** source/Reloaded.Mod.Launcher.Lib/Utility/ActionWrappers.cs:47.
**Fix:** Complete a TaskCompletionSource<T> from the posted callback, including null results, exceptions and cancellation.
**Startup:** Conditional helper callers. Static analysis only; no claim that this causes the observed launcher startup delay.

#### F20. Eager codec initialization and unconditional settings/registry writes
**Impact:** Setup constructs JxlImageConverter before pack operations and re-registers protocols/associations and rewrites loader settings each start.
**Files:** source/Reloaded.Mod.Launcher.Lib/Setup.cs:32, source/Reloaded.Mod.Launcher.Lib/Setup.cs:215, source/Reloaded.Mod.Launcher.Lib/Setup.cs:254, source/Reloaded.Mod.Launcher.Lib/Setup.cs:284.
**Fix:** Initialize codecs on first use, write settings/registrations only when changed and dispose registry keys.
**Startup:** Launcher. Constructor/file/registry sites confirmed; codec native-initialization cost is not measured.

#### F21. Publishing supplies deferred compiled-regex sequences per file
**Impact:** Two Select pipelines defer regex construction and are passed into the matcher for each asset file; re-enumeration would repeatedly compile the same user patterns.
**Files:** source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/PublishModDialogViewModel.cs:247, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/PublishModDialogViewModel.cs:251.
**Fix:** Materialize each compiled pattern list once per operation; verify matcher enumeration and add an appropriate timeout policy.
**Startup:** No; publishing large mods only.
**Caveat:** Matcher implementation is external and was not inspected. This is a bounded follow-up candidate, not a measured compilation count or confirmed startup bottleneck. Runtime patterns cannot be replaced with GeneratedRegex.

### Low

#### F22. Publish/rendering/runtime choices remain hypotheses
**Impact:** Launcher publishing lacks R2R while the loader enables it; Windows Desktop dependency, runtime XAML, DPI and transparent chrome may affect startup/rendering and Linux portability.
**Files:** source/Publish.ps1:65, source/Publish.ps1:72, source/Reloaded.Mod.Loader/Reloaded.Mod.Loader.csproj:9, source/Reloaded.Mod.Launcher/App.xaml.cs:82.
**Fix:** Separately compare matched R2R publishes and opaque/DPI-aware windows under Windows/Wine; inventory mod desktop-framework requirements before changing them.
**Startup:** Launcher render/startup and loader hosting.
**Caveat:** No first-paint trace, DPI screenshot, JIT count or supported-framework migration assessment was performed. Do not infer “100 assemblies JIT” or guaranteed faster opaque windows from the source alone.

## Baseline measurements

Raw five-sample results: [tools/performance/baseline-linux.json](tools/performance/baseline-linux.json).
Build/run commands and scenario definitions: [tools/performance/README.md](tools/performance/README.md).
The harness calls production IO code; the runtime-enumeration scenario copies only the dependency
installer's enumeration/filter prefix and is explicitly a proxy.

Host: Ryzen 7 9800X3D, CachyOS x64, SDK 11.0.100, actual runtime .NET 10.0.14,
IO assembly 2.8.0 targeting net7.0, fixture storage on the repository's **btrfs** filesystem.
All builds and scenario runs were capped at 8 GiB RAM / 2 GiB swap using systemd-run.

Each row has five fresh-process samples after one discarded process. Timers exclude process launch,
fixture generation and case-specific preload; remaining first-call JIT/type initialization is included.
Files are cache-warm from generation. No cold-disk, production net9 Windows, game asset, or GUI claims.
Allocation is process-wide managed allocation, not retained heap, native memory or peak RSS.
Service timing includes recursive watchers with a synchronous test context and no UI subscribers.
Fixtures have sparse dependencies in ten-mod groups. Export flags are metadata only: **no real mod DLLs
or IExports execution are present**. Large/malformed profiles also contain PluginData, so comparisons
against clean fixtures change more than file-tree shape.

| Mods | Profile | Case | Median ms | Min–max ms | Allocated MB |
|---:|---|---|---:|---:|---:|
| 50 | clean | discovery | 9.205 | 9.101–9.766 | 0.789 |
| 50 | clean | double-discovery | 10.702 | 10.423–10.879 | 1.532 |
| 50 | clean | dependencies | 1.327 | 1.271–1.361 | 0.490 |
| 50 | clean | sort | 0.722 | 0.710–0.842 | 0.031 |
| 50 | clean | app-list | 0.692 | 0.679–0.726 | 0.009 |
| 50 | clean | refresh | 1.535 | 1.519–1.557 | 0.060 |
| 50 | clean | services | 42.282 | 35.364–47.233 | 7.119 |
| 50 | clean | runtime-enumeration | 1.953 | 1.870–2.179 | 0.125 |
| 50 | metadata | discovery | 9.845 | 9.733–10.341 | 0.852 |
| 50 | metadata | refresh | 1.981 | 1.915–2.479 | 0.082 |
| 50 | malformed | discovery | 2030.195 | 2029.784–2030.613 | 0.949 |
| 50 | malformed | double-discovery | 4059.651 | 4056.987–4067.188 | 1.832 |
| 50 | large | discovery | 11.507 | 11.355–12.010 | 1.133 |
| 50 | large | services | 92.762 | 90.786–94.303 | 21.537 |
| 50 | large | runtime-enumeration | 4.655 | 4.276–5.492 | 3.164 |
| 200 | clean | discovery | 11.207 | 10.963–11.539 | 2.993 |
| 200 | clean | double-discovery | 14.393 | 14.218–14.579 | 5.968 |
| 200 | clean | dependencies | 4.511 | 4.388–4.879 | 8.009 |
| 200 | clean | sort | 0.879 | 0.814–1.098 | 0.368 |
| 200 | clean | app-list | 0.717 | 0.715–0.733 | 0.037 |
| 200 | clean | refresh | 1.899 | 1.890–2.015 | 0.235 |
| 200 | clean | services | 72.737 | 72.290–76.818 | 20.935 |
| 200 | clean | runtime-enumeration | 2.273 | 2.240–2.454 | 0.456 |
| 200 | metadata | discovery | 12.117 | 11.757–12.290 | 3.240 |
| 200 | metadata | refresh | 2.424 | 2.339–2.554 | 0.322 |
| 200 | malformed | discovery | 2032.151 | 2031.804–2041.823 | 3.326 |
| 200 | malformed | double-discovery | 4065.475 | 4062.980–4073.758 | 6.640 |
| 200 | large | discovery | 13.871 | 13.652–14.034 | 3.521 |
| 200 | large | services | 195.026 | 189.399–207.013 | 52.483 |
| 200 | large | runtime-enumeration | 7.949 | 7.666–8.382 | 7.485 |
| 500 | clean | discovery | 16.195 | 15.739–20.394 | 7.392 |
| 500 | clean | double-discovery | 25.737 | 24.753–27.045 | 14.810 |
| 500 | clean | dependencies | 21.345 | 20.630–25.319 | 45.528 |
| 500 | clean | sort | 1.333 | 1.306–1.443 | 2.109 |
| 500 | clean | app-list | 0.788 | 0.775–0.801 | 0.083 |
| 500 | clean | refresh | 2.823 | 2.735–3.178 | 0.580 |
| 500 | clean | services | 147.130 | 139.720–150.275 | 47.795 |
| 500 | clean | runtime-enumeration | 4.269 | 3.995–4.536 | 1.104 |
| 500 | metadata | discovery | 16.991 | 16.253–18.343 | 8.007 |
| 500 | metadata | refresh | 3.349 | 3.223–3.874 | 0.796 |
| 500 | malformed | discovery | 2038.124 | 2035.926–2041.063 | 8.096 |
| 500 | malformed | double-discovery | 4081.387 | 4071.919–4083.761 | 16.225 |
| 500 | large | discovery | 19.623 | 19.160–21.513 | 8.286 |
| 500 | large | services | 432.074 | 415.106–486.671 | 113.919 |
| 500 | large | runtime-enumeration | 13.742 | 13.584–14.416 | 16.107 |

Reproductions: missing-file open exceeded a two-second bound (child killed); an empty runtime
installation with null callbacks threw NullReferenceException at DependencyInstaller.cs:202.
Neither reproduction changed application installations or downloaded anything.

The dependency result shows allocation growth worth fixing, but these small synthetic IO costs
cannot explain seconds of real managed/native mod startup without measuring the actual mod workload.
Pure SortMods is much cheaper than GetDependencies here; prioritize graph reuse over sorting micro-tuning.

## Revised Phase 1 order

Keep a separate branch per item. This is a provisional severity/frequency order, with Windows timings still pending.

| Order | Plan item | Evidence / acceptance gate |
|---:|---|---|
| 1 | 1.1 readiness/cancel/failure + mapping ownership | Correctness; test slow initialization beyond threshold, process exit, failure, cancel, DRM delay and stable handle counts. No speed baseline required. |
| 2 | New narrow updater reliability item (F04) | Reproduced null callback crash; test empty/success/failure/cancel with controlled installers and downloads before broad Phase 3 work. |
| 3 | 1.4 bounded IO and fail-fast JSON | Measured multi-second stalls; test missing/denied/sharing/malformed/cancel and preserve atomic writes. |
| 4 | 1.7 config snapshots, refresh batching and UI ownership | Measured metadata event storms plus synchronous UI source path; count scans, notifications and view-model rebuilds. |
| 5 | 1.5 dependency graph reuse | Measured 45.5 MB at N=500; preserve dependency ordering, cycles, missing IDs and duplicate-ID behavior. |
| 6 | 1.2 one loader discovery snapshot | Two source-confirmed reads; assert one parse per file in the real loader path. |
| 7 | 1.7 runtime-file pruning + watcher configuration | Measured proxy traversal allocation; preserve all runtime locations and verify watcher event behavior on Windows/Wine. |
| 8 | 1.7 async connectivity/dialogs and lazy resources | Source-confirmed blocking boundaries; collect offline and first-paint traces. |
| 9 | 1.3 export/ALC/type discovery | Build a real export-mod fixture first; preserve shared type identity and unload behavior. Promote if Windows measurements dominate. |
| 10 | 1.6 / remaining 1.7 / 1.9 | Conditional Steam/logging/GC/images/serialization/process costs; fix according to traces. |
| 11 | 1.8 DPI/rendering | Independent usability work after Windows/Wine screenshots and matched render measurements. |

Do not begin Phase 2 by changing all TFMs or removing Windows desktop requirements.
The existing delegate layer is a useful boundary, but process control, paths, configuration grids,
custom mod configurators and update installation need separate contracts and compatibility tests.
The plan's claim that native code “cannot see Wine PIDs” is too absolute: the useful constraint is
that Linux PIDs/process APIs and Wine's Win32 IDs/named objects require explicit translation or bridging.
Keep the loader inside Windows/Proton games. The native launcher rewrite and versioned updater layout
remain separate design projects; their time estimates and rollback behavior have not been validated here.

## Validation and resume state

Passed:
- Release x64 build of the harness and its IO/interfaces/installer dependencies: 0 warnings, 0 errors.
- Smoke validation of all eight ordinary scenarios.
- 45 baseline cases × five measured samples, plus one discarded process per case.
- Returned counts, dependency order and clean/metadata notification behavior checked; raw samples retained.
- Lexical scan and manual review corrections above.

Failed/environment-limited:
- A sandboxed systemd scope attempt could not access the user bus; the approved outside-sandbox rerun succeeded.
- WinBoat Docker inventory failed because the daemon was unavailable. systemctl reported docker.service/socket failed;
  journal showed iptables/nftables NAT PREROUTING rule creation failure and start-limit-hit.
  Its configured VM disk exists (4 GiB RAM / 2 vCPUs), but Windows testing did not run.

Not run / remaining Phase 0.2:
- Real LoadForCurrentProcess/EntryPoint and export-mod DLL timing, including a >30-second mod workload.
- Launcher.Lib application/configuration view-model construction and refresh with subscribers.
- Windows/Wine first paint, offline startup, native handle counts, actual update/rollback or DRM testing.
- Existing Windows test suite; its TestEnvironmoent rewrites Paths.LoaderConfigPath, so it must run in an isolated
  Windows account/profile or disposable Wine prefix rather than against the owner's live configuration.

Resume after the proposed host reboot:
1. Check `docker ps -a` and WinBoat health; do not assume reboot repaired Docker.
2. Run the existing shared-code harness in Windows as an additional platform baseline, recording guest CPU/RAM/runtime.
3. Add real plain/export fixture DLLs and an isolated loader host; use a disposable profile for loader config writes.
4. Exercise Launcher.Lib view models without UI, then instrument first paint separately.
5. Finish those baselines before performance fixes; Phase 1.1 remains the plan's correctness exception.

A Windows Desktop runtime 10.0.15 also exists in the default Wine prefix. It has not been used for this assessment.
Use a disposable prefix if taking that route. Do not mix its runtime with net9 Windows results without labeling it.

| Severity | Count | Top issue |
|---|---:|---|
| Critical | 2 | Unsuccessful initialization resumes the game; unbounded file retries |
| High | 8 | Reproduced runtime-installer crash, JSON stalls and repeated startup work |
| Medium | 11 | Conditional source findings; F21 remains an external-matcher follow-up candidate |
| Low | 1 | Deployment/rendering hypotheses |

These are AI-assisted findings, not a deterministic proof of complete coverage. Source-confirmed risks,
measured behavior and unverified candidates are labeled separately; validate changes with relevant
benchmarks and human review before shipping.
