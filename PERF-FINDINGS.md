# Phase 0 assessment: performance and reliability

Assessed 2026-12-08 against `458987f2` on branch `perf/phase-0-assessment`.
Production code is unchanged. Phase 0.1 is complete. Phase 0.2 now includes reproducible Linux
shared-code and native Windows loader/export/view-model baselines. Bootstrapper/EntryPoint, real
game assets, long initialization and rendered UI measurements remain pending.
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
**Caveat:** The Linux shared-code reconciliation case has no view-model subscribers. The Windows Launcher.Lib refresh case includes a rescan and real subscribers: at 500 metadata mods it measured 1000 rebuilds, 1545 ms and 933 MB allocated; WPF rendering is still excluded. Remove/search costs can become quadratic; the initial set differences themselves are hashed.

#### F08. Config services scan synchronously on the UI dispatcher
**Impact:** Setup schedules three service constructors at Send priority; dependency checks force further refreshes and background refreshes synchronously Send collection changes to the UI.
**Files:** source/Reloaded.Mod.Launcher.Lib/Setup.cs:31, source/Reloaded.Mod.Launcher.Lib/Setup.cs:264, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:93, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:114, source/Reloaded.Mod.Loader.IO/Services/ModConfigService.cs:40.
**Fix:** Separate background discovery/parsing from one UI publication; share the snapshot with dependency checks.
**Startup:** Launcher. Three real IO config services take 147 ms for 500 clean mods and 432 ms for the larger metadata/tree fixture on Linux. Windows config-service plus application/configuration view-model construction measured 190 ms at 500 metadata mods with an inline test context.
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

#### F11. Export mods load twice and repeatedly scan types
**Impact:** The export path unloads its initial ALC and loads again; both calls obtain all types, while exports also use whole-assembly scans and linear type lookup.
**Files:** source/Reloaded.Mod.Loader/Mods/PluginManager.cs:234, source/Reloaded.Mod.Loader/Mods/PluginManager.cs:246, source/Reloaded.Mod.Loader/Mods/PluginManager.cs:274, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:90.
**Fix:** Investigate a single-load export design or cached type metadata, preserving type identity and unload semantics; cache discovered interface types rather than mutable instances.
**Startup:** Managed export mods, plus MakeInterfaces calls. Windows measured 400 plain assembly-load events and 201 export assembly-load events for 500 mods (100 export mods). The cached mixed startup median was 3.229 seconds; fresh metadata was 3.868 seconds. These are combined IL test-host startup costs, not isolated export overhead or shipping R2R timings.
**Caveat:** Collectibility is selected from HasExports/CanUnload. Its ReadyToRun effect is unverified here; do not change the policy on that assumption.

### Medium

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
**Startup:** Launch and launcher polling. Windows measured 261 handles before 512 successful Exists probes and 773 afterward, with no Gen 0 collection; forced finalization returned the count to 261.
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

## Linux shared-code baseline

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

## Native Windows baseline after reboot

Docker recovered after reboot, and WinBoat was reachable through its authenticated RDP RemoteApp
interface. No firewall or Docker configuration was changed. The VM ran Windows 11 Pro build 26200,
2 virtual CPU cores and 4 GB RAM, with fixtures on its local NTFS disk. The binaries were copied
from the narrow RDP test share to a temporary NTFS folder before measurement.

Raw results: [tools/performance/baseline-windows-winboat.json](tools/performance/baseline-windows-winboat.json).
All **66 cases passed**, with five measured fresh-process samples plus one discarded process each:
45 shared-code cases on self-contained **.NET 10.0.15**, and 21 loader/view-model cases on
self-contained **.NET 9.0.23 Desktop**. This differs from the Linux runtime patch, CPU allocation,
filesystem and host; cross-platform differences are not optimization gains.

The Windows host calls actual `new Loader().LoadForCurrentProcess()`, verifies that every managed
fixture's Start ran, and counts plain/export assembly-load events. Mixed fixtures use 20% export mods.
Cached/fresh refers to CanUnload/HasExports metadata; filesystem caches are warm. Each fresh sample
resets that metadata outside timing. No-op fixtures exercise loader machinery, not real game assets.
Application DLLs are Release IL builds: the shipping loader's ReadyToRun publish was not reproduced,
and bootstrapper/EntryPoint hooks and its final GC are excluded. These are test-host baselines,
not shipping startup predictions or evidence about collectible-ALC ReadyToRun behavior.

Launcher tests construct the real config services, ApplicationViewModel and ConfigureModsViewModel.
They use an inline synchronization context on the console main MTA thread and a stub process watcher;
initial process enumeration still runs. They include synchronous library work and real list subscribers,
but exclude WPF layout, dispatcher queuing, CanExecute evaluation by controls, first paint and GPU cost.
Timer/watcher/log cleanup is outside the measured interval, and each sample exits its process.

| Mods | Profile | Windows host case | Median ms | Min–max ms | Allocated MB |
|---:|---|---|---:|---:|---:|
| 50 | metadata | loader-assets | 40.796 | 39.970–43.671 | 1.898 |
| 50 | metadata | loader-mixed-cached | 324.851 | 317.844–354.151 | 3.164 |
| 50 | metadata | loader-mixed-fresh | 368.677 | 364.431–406.659 | 4.064 |
| 50 | metadata | launcher-init | 53.428 | 50.203–54.385 | 4.457 |
| 50 | metadata | launcher-refresh | 27.610 | 26.627–31.956 | 10.576 |
| 50 | malformed | loader-assets | 2122.180 | 2120.903–2130.951 | 1.989 |
| 50 | large | loader-assets | 49.047 | 48.674–356.542 | 2.177 |
| 200 | metadata | loader-assets | 67.552 | 62.829–115.404 | 12.616 |
| 200 | metadata | loader-mixed-cached | 1169.315 | 1128.906–1208.350 | 17.801 |
| 200 | metadata | loader-mixed-fresh | 1400.545 | 1387.007–1488.173 | 20.695 |
| 200 | metadata | launcher-init | 79.790 | 78.686–85.559 | 8.930 |
| 200 | metadata | launcher-refresh | 302.327 | 283.708–347.120 | 155.288 |
| 200 | malformed | loader-assets | 2148.191 | 2137.713–2153.351 | 12.823 |
| 200 | large | loader-assets | 70.026 | 66.604–81.564 | 13.010 |
| 500 | metadata | loader-assets | 118.648 | 111.591–120.963 | 57.660 |
| 500 | metadata | loader-mixed-cached | 3229.237 | 3091.587–3246.870 | 70.463 |
| 500 | metadata | loader-mixed-fresh | 3867.857 | 3770.811–5401.186 | 77.367 |
| 500 | metadata | launcher-init | 190.490 | 128.485–201.975 | 17.839 |
| 500 | metadata | launcher-refresh | 1545.161 | 1478.158–1588.741 | 933.278 |
| 500 | malformed | loader-assets | 2198.781 | 2179.379–2208.171 | 57.705 |
| 500 | large | loader-assets | 130.912 | 125.547–146.608 | 57.898 |

The 500-mod metadata refresh produced **1000 collection notifications and 1000 view-model rebuilds**,
with a 1545 ms median and 933 MB managed allocation. The shared-code refresh at the same size took
3.473 ms on .NET 10 and had no subscribers; these scenarios also differ in rescan/setup and runtime,
so their time difference cannot be assigned exclusively to subscribers. The rebuild count is direct evidence.

At 500 mixed mods the loader observed **400 plain and 201 export assembly-load events**: two loads
per export mod plus the shared export assembly. That confirms the repeated-load path, but does not
establish the speedup of a future single-load design or explain real Femc asset loading time.

The mapping diagnostic measured **261 → 773 → 261 handles** across 512 successful Exists calls
and subsequent forced finalization. No Gen 0 collection occurred during the probe. This confirms
nondeterministic retention, not permanently unreclaimable handles. Its forced GCs are diagnostic-only.
The empty null-callback runtime-installation probe also reproduced NullReferenceException on Windows.

The test account had no existing Reloaded profile. The harness refused existing profiles, created
only a marked temporary profile per sample and removed it afterward. The driver verified profile
absence after the suite. A separate post-run cleanup inventory confirmed zero owned scratch directories, zero harness
processes, no Reloaded profile and no installed system .NET runtime; it is retained in the raw results. Harness source hashes match the executed bundle; the raw
results identify the production-source parent commit and instrumentation hashes separately.

## Revised Phase 1 order

Keep a separate branch per item. This is a provisional severity/frequency order, with Windows timings still pending.

| Order | Plan item | Evidence / acceptance gate |
|---:|---|---|
| 1 | 1.1 readiness/cancel/failure + mapping ownership | Correctness; test slow initialization beyond threshold, process exit, failure, cancel, DRM delay and stable handle counts. No speed baseline required. |
| 2 | New narrow updater reliability item (F04) | Reproduced null callback crash; test empty/success/failure/cancel with controlled installers and downloads before broad Phase 3 work. |
| 3 | 1.4 bounded IO and fail-fast JSON | Measured multi-second stalls; test missing/denied/sharing/malformed/cancel and preserve atomic writes. |
| 4 | 1.7 config snapshots, refresh batching and UI ownership | Measured metadata event storms plus synchronous UI source path; count scans, notifications and view-model rebuilds. |
| 5 | 1.3 export/ALC/type discovery | Real managed fixtures now exercise this path; repeated export assembly loads are observed. Profile/match the shipping R2R build before redesigning type sharing. |
| 6 | 1.5 dependency graph reuse | Measured 45.5 MB at N=500; preserve dependency ordering, cycles, missing IDs and duplicate-ID behavior. |
| 7 | 1.2 one loader discovery snapshot | Two source-confirmed reads; assert one parse per file in the real EntryPoint path. |
| 8 | 1.7 runtime-file pruning + watcher configuration | Measured proxy traversal allocation on both platforms; preserve runtime locations and verify watcher event behavior on Windows/Wine. |
| 9 | 1.7 async connectivity/dialogs and lazy resources | Source-confirmed blocking boundaries; collect offline and first-paint traces. |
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
- Linux Release x64 harness build and original 45 cases × five measured samples.
- Native Windows self-contained test publishes, with existing NU1603/unsupported-TFM warnings and no errors on the corrected build.
- Corrected Windows smoke: all 13 cases, actual mod Start validation and list rebuild counts.
- Windows full suite: all 66 cases × five measured samples, plus one discarded process per case.
- Windows mapped-handle and null-callback installer probes; no downloads or runtime installers ran.
- Executed harness source hashes verified against the saved results; production source remains unchanged.
- Post-run guest cleanup verified: no test processes, owned scratch directories, Reloaded profile or system .NET installation.

Failed checks, corrected or superseded:
- Before reboot, Docker failed NAT rule initialization. After reboot, Docker/WinBoat inventory and authenticated Windows execution succeeded.
- Initial new test-host compilation missed System.IO imports and an IoC alias; corrected before successful builds.
- First Windows smoke failed because the test host duplicated IoC's LoaderConfig registration. The harness was corrected; the next smoke and full suite passed.
- The prior sandbox-only systemd bus check needed approved outside-sandbox execution.

Not run / remaining measurements:
- Bootstrapper/EntryPoint, create-suspended/injection behavior, DRM/ASI paths, and a real >30-second game/mod workload.
- Matched shipping-loader ReadyToRun timings and actual mod asset work.
- Windows/Wine first paint, offline startup, UI/DPI screenshots, configurator CanExecute and real update/rollback.
- Existing general Windows test suite: its TestEnvironmoent rewrites Paths.LoaderConfigPath and must use an isolated profile.

Next: use a separate branch for Phase 1.1's ready/failure/cancel/exit contract and mapping ownership.
Its correctness exception allows it before the remaining performance traces. Keep progress/status
changes compatible with the C++ bootstrapper and test delayed DRM initialization explicitly.
The default Wine prefix was not used or changed.

| Severity | Count | Top issue |
|---|---:|---|
| Critical | 2 | Unsuccessful initialization resumes the game; unbounded file retries |
| High | 9 | Reproduced installer crash, refresh rebuild storm and repeated loader/startup work |
| Medium | 10 | Conditional source findings; F21 remains an external-matcher follow-up candidate |
| Low | 1 | Deployment/rendering hypotheses |

These are AI-assisted findings, not a deterministic proof of complete coverage. Source-confirmed risks,
measured behavior and unverified candidates are labeled separately; validate changes with relevant
benchmarks and human review before shipping.
