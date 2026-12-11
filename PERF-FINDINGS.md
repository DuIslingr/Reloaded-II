# Performance and reliability findings

Current validation and focused upstream review units are recorded in [the Phase 1 index](tools/performance/PHASE1-REVIEW.md). Validated changes are merged to the fork; Wine trash, shared launcher R2R, and general identity-changing export loads retain the documented compatibility limits.

The initial [.NET 10/11 comparison](tools/performance/RUNTIME-COMPARISON.md) found a real P3R/Femc compatibility blocker. The [subsequent library fix and retest](tools/performance/P3R-HOOK-FIX.md) resolves it by loading FASM before its constrained buffers, preserving native bytes and ASLR flags. Both runtimes now pass the game startup/stability checks and native regressions. The [.NET 11 migration](tools/performance/NET11-MIGRATION.md) now updates the application hosts while reusing compatible shared-library assets. Its report records the final Windows/Wine checks, P3R menu evidence, performance results and remaining test limits.

## Library audit progress

The [Messaging receive-path and listener-policy item](tools/performance/LIBRARY-MESSAGING-AUDIT.md) is completed and validated. Its report corrects the earlier wire-type-255 assumption, records bounded decompression and codec/serializer validation, and separates the fork's source fixes from the application's unchanged released NuGet dependencies. The application now refuses external listening without a nonblank password. Hooks and Buffers remain the next unfinished library audits; the updater redesign follows them. Output-folder cleanup remains deferred until after the UI rewrite.

## Historical Phase 0 assessment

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
**Startup:** Every injected launch. Reproduced on Windows with the official 1.31.0 bootstrapper/loader and an owned native HelloWorld fixture: a mod's 32-second Start was still incomplete when the 30-second timeout was acknowledged and the native process ran/exited. This is a synthetic reproduction, not a real game's asset workload.
**Caveat:** An infinite wait alone is insufficient: SetupLoader catches failures, and the DRM-delay path intentionally defers mod loading. Preserve that behavior and version any shared status change compatibly with the bootstrapper.
**Resolution (Phase 1.1):** Implemented versioned ready/deferred/failed status, cancellable waiting beyond the notice threshold, owned-process failure/cancel cleanup, and mapping/view ownership. The final 12-case native Windows matrix and 15 new unit cases passed. See [contract and validation](tools/performance/READINESS.md); broader regression-suite failures remain explicitly recorded there.

#### F02. File open/move failures can retry forever (4 entry points)
**Impact:** Missing files, permissions and permanent IO errors can hang config loading or installation indefinitely.
**Files:** source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:54, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:77, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:94, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:116, source/Reloaded.Mod.Loader.IO/Utility/IOEx.cs:150.
**Fix:** Bound retries to transient sharing errors; propagate permanent errors and cancellation rather than returning null or apparent success.
**Startup:** Config reads and writes; also updates. Missing-file OpenFile remained running at the two-second probe limit and was terminated by the harness. The other paths are source-confirmed.

**Resolution (Phase 1.4):** Open/move helpers now retry only sharing/lock conflicts with a one-second retry budget; permanent errors and cancellation propagate. The final missing-file probe returns `FileNotFoundException` in 2.45 ms. Native Windows source-lock timeout/release/cancel and file-preservation tests passed. See [contract and reproduction](tools/performance/README.md#phase-14-bounded-io-and-fail-fast-json).

### High

#### F03. Malformed configs incur six useless backoffs (2 readers)
**Impact:** One invalid JSON file adds 2016 ms of scheduled sleeps per scan, then ConfigReader silently drops it.
**Files:** source/Reloaded.Mod.Loader.IO/Config/IConfig.cs:53, source/Reloaded.Mod.Loader.IO/Config/IConfig.cs:102, source/Reloaded.Mod.Loader.IO/ConfigReader.cs:52.
**Fix:** Fail fast on JSON/schema errors, retry bounded transient IO only, and surface the offending path; propagate cancellation through scan/read.
**Startup:** Loader and launcher scans. Measured at approximately 2.03 seconds for one scan and 4.06 seconds for two across the tested sizes.

**Resolution (Phase 1.4):** Both readers parse once, reject a null config with a path-bearing `JsonException`, preserve generated/reflection serialization and sanitization, and propagate cancellation through discovery/read. Tolerant discovery reports skipped paths to diagnostics, the launcher error UI and loader logging. Final malformed-scan medians are 20.4–25.5 ms (one scan) and 28.0–34.7 ms (two); rendered error dialogs were not tested. See [sanitized evidence](tools/performance/baseline-bounded-io.json).

#### F04. Runtime installation can crash on the updater's null callbacks
**Impact:** OnApplySelfUpdate supplies null progress/status callbacks; the installer calls them directly, and it does not await its download producer or check installer exit codes.
**Files:** source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/ModLoaderUpdateDialogViewModel.cs:111, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:154, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:184, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:202, source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:216.
**Fix:** Make optional callbacks null-safe, await both producer and consumer, propagate download/installer failures, and validate completion before continuing the update.
**Startup:** Conditional, when an update needs runtimes. An empty-workload call with the same null arguments reproduced NullReferenceException at line 202 without downloading or installing anything. The status-callback and producer/exit-code issues are source-confirmed, not exercised.
**Caveat:** This demonstrates a reachable failure mechanism, not the cause of every reported self-update failure. The external updater's replacement/rollback guarantees were not audited.

**Resolution (F04):** Optional callbacks are null-safe; download and install workers are both awaited, peer work stops on failure, and installer exit codes are checked. The final isolated suite passed 28/28 cases on Linux and native Windows. See [contract and reproduction](tools/performance/README.md#f04-runtime-installer-reliability) and [sanitized results](tools/performance/baseline-runtime-install.json).

#### F05. Hooks discovery and application loading independently scan mods
**Impact:** The normal EntryPoint path parses installed mod configs twice; malformed-file penalties multiply.
**Files:** source/Reloaded.Mod.Loader/EntryPoint.cs:70, source/Reloaded.Mod.Loader/Loader.cs:115, source/Reloaded.Mod.Loader/Loader.cs:133, source/Reloaded.Mod.Loader.IO/Config/ApplicationConfig.cs:121.
**Fix:** Keep an initialization-scoped snapshot and pass it to both consumers; retain explicit invalidation for later runtime mod operations.
**Startup:** Normal loader initialization. The harness measures the two shared discovery calls, not EntryPoint.
**Caveat:** This is not unconditional traversal of asset trees: GetAllMods requests recurseOnFound:false and stops below a discovered mod. Unrecognized folder trees are still visited.

**Resolution (1.2):** Hook lookup and application loading share an initialization-scoped catalog. Parsed config instances are reused; public output lists retain independently editable membership. The catalog is released after success/failure and disposal, while later runtime operations scan afresh. Native tests count one malformed-file diagnostic across two lookups and startup, verify the same valid config reaches the loaded mod, and check runtime installation/failure invalidation. The portable 225-sample matrix is rerun as regression coverage; its deliberate `double-discovery` case still measures two independent public IO calls, so it does not measure this loader-level cache or justify a startup speed claim.

#### F06. Dependency resolution rebuilds the graph for every enabled mod
**Impact:** Dictionary/node construction repeats, edge lists reserve all-mod capacity, and SortMods repeatedly scans for an unvisited root.
**Files:** source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:325, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:345, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:371, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:437.
**Fix:** Build one ID-indexed graph per resolution, reserve actual dependency counts and visit roots once; preserve existing order/cycle/missing-dependency semantics.
**Startup:** Loader dependency resolution. At 500 mods the sparse fixture allocates 45.5 MB for GetDependencies alone, versus 0.49 MB at 50.

**Resolution (1.5):** Multi-root resolution builds one case-insensitive ID dictionary and shares traversal state; edge capacity follows actual dependency count. Sorting visits roots once and uses iterative DFS to preserve cycle/order behavior without exhausting the process stack. Loader config paths are keyed by ID rather than deep config equality. In the immediate before/after 500-mod fixture, resolution changes from 20.10 ms / 45,527,696 bytes to 1.03 ms / 224,544 bytes. Sort allocations fall from 2,108,744 to 171,104 bytes, with first-call time slightly higher (1.22 to 1.32 ms). Both shipping targets pass 71 portable tests plus four Windows-only skips and 79/79 native Windows tests, including duplicate IDs, external roots, missing/optional dependencies, cycles and a 10,000-node chain. Optional dependency ordering remains unchanged; upstream issue #176 is separate. See [comparison and limits](tools/performance/baseline-dependency-graph.json).
**Caveat:** ModConfig already overrides GetHashCode with ModId at line 496. Claude's expensive-hash claim is incorrect; deep equality remains relevant to equality-based collection operations.

#### F07. An unchanged metadata-bearing refresh generates 2N collection events
**Impact:** Independently parsed JSON PluginData compares unequal, so refresh adds N items and removes N; subscribed application/view-model handlers can rebuild repeatedly.
**Files:** source/Reloaded.Mod.Loader.IO/Structs/PathTuple.cs:36, source/Reloaded.Mod.Loader.IO/Utility/Collections.cs:17, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/ApplicationViewModel.cs:159, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Application/ConfigureModsViewModel.cs:115.
**Fix:** Reconcile by stable path/ID, update existing values and coalesce notifications/rebuilds while retaining change notification for edited fields.
**Startup:** Launcher startup refreshes and ongoing watcher/update activity. Measured 100/400/1000 events at 50/200/500 metadata mods, versus zero for unchanged empty-PluginData fixtures.
**Caveat:** The Linux shared-code reconciliation case has no view-model subscribers. The Windows Launcher.Lib refresh case includes a rescan and real subscribers: at 500 metadata mods it measured 1000 rebuilds, 1545 ms and 933 MB allocated; WPF rendering is still excluded. Remove/search costs can become quadratic; the initial set differences themselves are hashed.

**Resolution, equality portion:** `30d82f4b` compares parsed PluginData JSON by value in mod/app/user configs without serializing arbitrary runtime plugin objects. Final native Windows refresh at 500 mods produces zero events/rebuilds, 54.6 ms and 10.6 MB allocated (five samples). Linux shared reconciliation adds comparison work (about 5 ms / 1.36 MB at 500 metadata mods) while removing the subscriber storm. Real edits remain observable. Atomic publication, batching edited snapshots and service thread ownership remain the next part of this item. See [evidence](tools/performance/baseline-metadata-equality.json).

#### F08. Config services scan synchronously on the UI dispatcher
**Impact:** Setup schedules three service constructors at Send priority; dependency checks force further refreshes and background refreshes synchronously Send collection changes to the UI.
**Files:** source/Reloaded.Mod.Launcher.Lib/Setup.cs:31, source/Reloaded.Mod.Launcher.Lib/Setup.cs:264, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:93, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:114, source/Reloaded.Mod.Loader.IO/Services/ModConfigService.cs:40.
**Fix:** Separate background discovery/parsing from one UI publication; share the snapshot with dependency checks.
**Startup:** Launcher. Three real IO config services take 147 ms for 500 clean mods and 432 ms for the larger metadata/tree fixture on Linux. Windows config-service plus application/configuration view-model construction measured 190 ms at 500 metadata mods with an inline test context.
**Caveat:** Merely moving the existing constructors to Task.Run is insufficient: synchronization-context ownership, dictionaries and watcher callbacks need an explicit threading contract.

**Foundation completed:** `1168e621` publishes complete snapshots/indexes on the owner context, preserves retained tuple identity/order, batches edited refreshes into one Reset, and owns watcher lifetime. `d6d728b7` closes input handles before parsing and coordinates config byte reads/commits; native Windows exposed that delete sharing alone does not make `File.Move(overwrite)` replace an open target. Both IO targets passed 71/71 native Windows cases and 63 portable Linux cases each. Actual edited launcher refreshes produced one event/rebuild at all three sizes (30 native samples including unchanged controls). Existing Windows loader/IO 71/71, updater 3/3 and combined 74/74 passed this run; this does not prove the earlier intermittent loopback failure eliminated. Background constructor scans and duplicate dependency-check refreshes remain the next part of F08. See [snapshot evidence](tools/performance/baseline-config-snapshots.json).

**Startup publication completed:** Service construction now runs off the dispatcher after initial render/loaded work has had priority, with complete owner-context catalog binding before update work starts. The first dependency check reuses the initialized snapshot; the later check after possible updates retains forced discovery for unreliable watcher/filesystem cases. Shutdown disposes the catalog group. Native tests passed 12/12 (four catalog tests plus eight dispatcher tests), the combined regression group passed 74/74, and the Linux rerun passed 225 samples. A gated discovery test verified owner-thread responsiveness; no rendered first-paint speed claim is made. See [startup evidence](tools/performance/baseline-startup-catalog.json).

#### F09. Runtime dependency discovery traverses excluded mod asset trees
**Impact:** Directory.GetFiles materializes every installed file before excluding Mods/Apps/User/etc.; filtering also allocates relative strings and Split arrays.
**Files:** source/Reloaded.Mod.Installer.DependencyInstaller/DependencyInstaller.cs:19, source/Reloaded.Mod.Launcher.Lib/Setup.cs:38.
**Fix:** Prune excluded roots before traversal, enumerate runtimeconfig files directly and preserve support for every supported runtime-bearing location.
**Startup:** Awaited launcher dependency check. The copied enumeration/filter prefix allocates 16.1 MB on the 500-mod larger fixture. Registry/runtime resolution and network time are excluded.

**Resolution:** Discovery now enumerates matching runtime config names and prunes the same six top-level exclusions before descending. Launcher-root files and all other nested layouts remain supported, including Loader/x86, Loader/x64 and updater folders. The benchmark calls this production helper directly. At 500 mods in the larger fixture, the immediate comparison is 13.05 ms / 16,107,424 bytes before and 1.44 ms / 26,136 bytes after (five samples each); all 225 portable baseline samples pass. Filesystem suffix/exclusion and missing-root tests are included with the harmless installer regression suite. No registry resolution, real runtime installation or fix for upstream #226's shared-mod download loop is claimed. See [evidence](tools/performance/baseline-runtime-discovery.json).

#### F10. Networking occurs behind synchronous UI/type-initialization boundaries
**Impact:** Update's field initializer tries up to seven synchronous URLs; the update dialog constructor blocks on release retrieval; package import synchronously waits for a download.
**Files:** source/Reloaded.Mod.Launcher.Lib/Update.cs:54, source/Reloaded.Mod.Launcher.Lib/Update.cs:350, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/ModLoaderUpdateDialogViewModel.cs:60, source/Reloaded.Mod.Launcher.Lib/Startup.cs:167.
**Fix:** Use cancellable asynchronous operations with bounded timeouts and async dialog initialization; let actual requests determine connectivity.
**Startup:** Launcher update/dependency work and conditional package-import/dialog paths. No offline/network timings collected; do not claim a demonstrated deadlock.

**Progress, connectivity:** `Update` type initialization no longer sends requests. Its advisory flag remains writable/optimistic; optional background startup update checks explicitly await a parallel three-second probe, preserving quiet offline startup without a session-long negative cache. The existing synchronous API forwards to a new cancellable asynchronous check. Injected handlers test status/failure, first-success concurrency, caller cancellation and a deadline with late-response disposal even when cancellation is ignored. All 22 connectivity/dispatcher/startup Windows cases pass, and 225 portable samples pass. The combined regression group is 78/79: the previously recorded `LnlServerHost.LoadedModsCount` timeout recurred; do not report that group as clean. Fixture readiness/lifetime correction is a separate next change. Release metadata, pack import and dialog dispatch remain open. See [evidence](tools/performance/baseline-startup-connectivity.json).

**Progress, update dialog:** The viewmodel constructor no longer fetches release notes. The dialog starts optional metadata after Loaded, with a ten-second budget; close/cancellation prevents late property publication. Four existing asynchronous update-check callbacks now await dispatcher posts. Injected fetch/queued-owner tests cover pending work, fallback/error/deadline behavior, pre-cancellation and closing with a UI update already queued. The native dialog/startup group passes 30/30 and the corrected-fixture combined group 79/79; launcher build and 225 portable samples pass. No rendered first-paint or actual self-update/install claim; pack import and legacy synchronous download/install callbacks remain separate. See [evidence](tools/performance/baseline-update-dialog.json).

**Progress, pack import:** WPF startup now awaits an async command handler for pack URLs. The existing download dialog provides progress/cancellation while response bytes stream to an owned temporary file, with a five-minute cancellation budget and declared-length validation. The file remains open through pack preview and is removed afterward; pending workers are observed on cancellation/dialog failure. Eleven injected-transport/file-lifetime cases join the native startup group (41/41), with 79/79 corrected-fixture regressions and 225 portable samples passing. The synchronous entrypoint remains for compatibility; other legacy command branches and self-update callbacks keep their existing contracts. No actual external download/install or rendered protocol-flow claim. See [evidence](tools/performance/baseline-pack-import.json).

#### F11. Export mods load twice and repeatedly scan types
**Impact:** The export path unloads its initial ALC and loads again; both calls obtain all types, while exports also use whole-assembly scans and linear type lookup.
**Files:** source/Reloaded.Mod.Loader/Mods/PluginManager.cs:234, source/Reloaded.Mod.Loader/Mods/PluginManager.cs:246, source/Reloaded.Mod.Loader/Mods/PluginManager.cs:274, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:90.
**Fix:** Investigate a single-load export design or cached type metadata, preserving type identity and unload semantics; cache discovered interface types rather than mutable instances.
**Startup:** Managed export mods, plus MakeInterfaces calls. Windows measured 400 plain assembly-load events and 201 export assembly-load events for 500 mods (100 export mods). The cached mixed startup median was 3.229 seconds; fresh metadata was 3.868 seconds. These are combined IL test-host startup costs, not isolated export overhead or shipping R2R timings.
**Real workload:** Five diagnostic P3R captures consistently entered `LoadModPlugin` 38 times for 22 mods: 16 mods twice. Those context-loading spans totaled 75.5–85.6 ms per capture. Repeated assembly-load events are also recorded; this does not establish which copies can safely share type identity.
**Caveat:** Collectibility is selected from HasExports/CanUnload. Its ReadyToRun effect is unverified here; do not change the policy on that assumption.

**Phase 1 progress:** Default-assembly type arrays now belong to their load context and are reused by `MakeInterfaces`, then cleared on disposal. Export normalization uses `Assembly.GetType` instead of scanning whole export assemblies. The initial context is retained only when every export already has its shared identity; otherwise the existing two-stage load remains necessary for compatibility. Export entrypoint selection remains the first concrete match, as in the old second pass. Native repeated-interface tests check fresh instances and release on provider unload. The 30-sample mixed matrix starts every fixture; at 500 mods cached/fresh medians are 2960/3527 ms versus the original 3229/3868 ms. These whole-startup measurements do not isolate cache benefits. Own-assembly export fixtures still report 201 export assembly loads: a general first-load redesign remains open, with collectibility/R2R unchanged. See [evidence and limits](tools/performance/baseline-loader-type-discovery.json).

### Medium

#### F12. Watchers start before configuration and lack a service disposal contract
**Impact:** Seven recursive watchers per service yield 21 for the three services, begin receiving events before handlers/properties are configured, and have no explicit service teardown.
**Files:** source/Reloaded.Mod.Loader.IO/Utility/FileSystemWatcherFactory.cs:22, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:36, source/Reloaded.Mod.Loader.IO/Services/ConfigServiceBase.cs:62.
**Fix:** Configure and attach handlers before enabling; consolidate notifications and add deterministic disposal without breaking published service APIs.
**Startup:** Launcher and later service lifetimes. Counts/configuration order are confirmed; exact restart counts and Wine inotify costs are not measured.
**Caveat:** Benchmarks use a new process per service sample so watchers cannot accumulate across samples.

**Resolution:** Each service now uses two recursive watchers (exact config files and directory names), configured with handlers before activation: six instead of 21 for the startup catalog. File events are coalesced by path after 75 ms quiet, with a 500 ms scheduling deadline under continuous traffic; directory/overflow recovery publishes a full batch. Publication sequencing retains newer updates/deletions when an older scan finishes late. Native tests pass 87/87 for each IO target, plus 12/12 startup and 79/79 existing regression cases. A 50-config subtree import emits one complete reset. In the larger 500-mod Linux fixture, constructor median changes from 406.1 ms / 114.1 MB to 60.2 ms / 21.6 MB. An additional comparison builds the old production revision in a disposable archive copy and uses identical benchmark code with a 650 ms wait; allocation remains 114.2 MB versus 21.6 MB, so the result is not explained by measuring only constructor return. Scheduling does not bound filesystem/dispatcher delays, and disposal does not join an already-running scan. See [evidence and limits](tools/performance/baseline-config-watchers.json).

#### F13. Explicit collections pause initialization/configuration
**Impact:** EntryPoint requests extreme memory pressure and a blocking compacting full GC after setting readiness; configurator execution and mod unloading also force collections.
**Files:** source/Reloaded.Mod.Loader/EntryPoint.cs:47, source/Reloaded.Mod.Launcher.Lib/Commands/Mod/ConfigureModCommand.cs:39, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:25, source/Reloaded.Mod.Loader/Mods/LoaderAPI.cs:43.
**Fix:** Profile pause duration, retained memory and unload behavior before replacing collection policy.
**Startup:** EntryPoint's return/ASI wait; other sites are interactive or unload-only.
**Measured:** Five diagnostic P3R captures spent 40.0–46.8 ms in the post-signal GC region, including 36.7–42.9 ms in the explicit blocking compacting collection. This is region wall time, not an independent runtime GC pause trace.
**Caveat:** The launched process can observe initialized before these collections finish; ASI waits for Initialize to return. Other GC sites and LOH churn remain unmeasured; collection policy is unchanged.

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

**Resolution:** Process trackers now retain one owned object per PID, close rejected/cancelled objects, subscribe before their initial scan and dispose retained objects on removal/disposal. Watcher callbacks borrow publisher-owned objects; the tracker opens an independent object. Update checks materialize one process scan for all apps and dispose their results. The PE parser now closes streams it opens (also on constructor failure), preserves caller-provided streams, and is disposed by EntryPoint. The new Windows exclusive-reopen test first failed and exposed the missing underlying stream disposal; final focused cases pass 11/11, startup 55/55, combined loader/IO/updater 81/81, with profile/cache cleanup, successful WPF build and 225 portable samples. Upstream [PR960](https://github.com/Reloaded-Project/Reloaded-II/pull/960) and its regression test are separate attributed commits. No isolated startup speed claim. See [evidence](tools/performance/baseline-resource-lifetimes.json).

#### F17. Three core config writers bypass existing generated serialization metadata
**Impact:** LoaderConfig, ApplicationConfig and ModConfig return supportsSerialize:false while source-gen contexts are available.
**Files:** source/Reloaded.Mod.Loader.IO/Config/LoaderConfig.cs:340, source/Reloaded.Mod.Loader.IO/Config/ApplicationConfig.cs:205, source/Reloaded.Mod.Loader.IO/Config/ModConfig.cs:482, source/Reloaded.Mod.Loader.IO/Config/IConfig.cs:157.
**Fix:** Test generated serialization against existing JSON, arbitrary PluginData types, indentation and internal-getter properties before enabling it.
**Startup:** Startup/config updates, not ordinary generated deserialization.
**Caveat:** ModUserConfig and ModSet already return true, contrary to the plan's “all config writes” wording. Contexts already use the default generation mode; simply “enable serialization in the contexts” is not the whole fix.

**Resolution for the three core writers:** LoaderConfig/ApplicationConfig/ModConfig now use cached generated metadata, preserving arbitrary runtime plugin values with a reflection fallback. Metadata-only generation is required: two new cases initially caught fast handlers bypassing that fallback. Final exact-byte/roundtrip/converter/private-getter/preservation cases pass within 83 portable tests per target (four Windows-only skips), and 91/91 native cases per shipping target. Startup 55/55 and combined loader/IO/updater 81/81 pass; WPF builds and all 225 portable baseline samples pass. Identical fresh-process bulk persistence of 500 mod configs plus app/loader configs falls from 33.7 to 21.3 ms median (five samples each), allocation 6.99 to 6.49 MB. This includes atomic file writes and is not a game startup claim. See [evidence](tools/performance/baseline-config-serialization.json).

**Plugin metadata follow-up:** The already-enabled ModUserConfig writer now uses the same runtime fallback: its new exact-byte case failed before correction. Plugin value lookup now uses GetRawText; six of seven new cases exposed invalid JSON from display ToString (strings, nulls and booleans). Both targets pass 91 portable cases with four Windows-only skips and 99/99 native cases; startup 55/55, combined 81/81, WPF build and 225 shared baseline samples pass. The interfaces target remains .NET Core3.1, whose reference API lacks direct JsonElement deserialization. A task-scoped BenchmarkDotNet comparison rejected UTF8 reserialization for its extra cost in small metadata; GetRawText retains a string allocation, and no speedup is claimed. See [evidence and comparison](tools/performance/baseline-plugin-json.json).

#### F18. Web download retries do not truncate their previous output
**Impact:** A shorter successful response after a failed longer attempt can leave trailing bytes; response streams are also not explicitly disposed.
**Files:** source/Reloaded.Mod.Loader.Update/Providers/Web/WebDownloadablePackage.cs:119, source/Reloaded.Mod.Loader.Update/Providers/Web/WebDownloadablePackage.cs:120.
**Fix:** Recreate/truncate the output on each retry, dispose the response stream and reuse an owned HTTP client where appropriate.
**Startup:** Download/update-only. Source-confirmed risk; fault-injected download reproduction pending.
**Caveat:** This code already streams with GetStreamAsync; a recommendation to add ResponseHeadersRead to GetAsync would not address this site.

**Resolution:** Each attempt now recreates the temporary file, disposes the HTTP body stream, and passes cancellation through the Polly retry delay. The four-retry exponential policy is unchanged. Five injected native HTTP cases pass, covering a long failed body followed by a shorter or empty success, repeated failures with closed streams, backoff cancellation and pre-cancellation; the existing combined group passes 81/81. Both shipping targets build. No external requests, installations or performance speedup claimed. See [evidence](tools/performance/baseline-download-retries.json).

#### F19. Generic dispatcher result polling has no completion signal
**Impact:** A null-returning reference callback never finishes; value-type defaults can pass the null test before the posted callback executes.
**Files:** source/Reloaded.Mod.Launcher.Lib/Utility/ActionWrappers.cs:47.
**Fix:** Complete a TaskCompletionSource<T> from the posted callback, including null results, exceptions and cancellation.
**Startup:** Conditional helper callers. Static analysis only; no claim that this causes the observed launcher startup delay.

**Resolution:** Replaced result polling with a completion source that waits for the posted callback, handles default/null results and propagates the original callback/posting error. Existing signatures remain available; a distinctly named awaitable action adapter supports startup publication. Native Windows tests passed 8/8 with owned profile/cache cleanup. This is a correctness fix, without a startup speed claim. See [evidence](tools/performance/baseline-dispatcher-completion.json).

#### F20. Eager codec initialization and unconditional settings/registry writes
**Impact:** Setup constructs JxlImageConverter before pack operations and re-registers protocols/associations and rewrites loader settings each start.
**Files:** source/Reloaded.Mod.Launcher.Lib/Setup.cs:32, source/Reloaded.Mod.Launcher.Lib/Setup.cs:215, source/Reloaded.Mod.Launcher.Lib/Setup.cs:254, source/Reloaded.Mod.Launcher.Lib/Setup.cs:284.
**Fix:** Initialize codecs on first use, write settings/registrations only when changed and dispose registry keys.
**Startup:** Launcher. Constructor/file/registry sites confirmed; codec native-initialization cost is not measured.

**Resolution:** Startup binds a lazy image-converter adapter, with initialization deferred until first conversion. Registry registration reads existing text/kind and writes only differences, closing owned key handles; the user environment value is also set only on change. Settings comparison reads persisted JSON before sanitization, ignores the runtime-only portable flag and preserves pending migrations rather than masking them. Fourteen native cases pass, including an actual owned 16×16 PNG/JPEG XL round trip, byte/timestamp preservation, migration, malformed-file preservation and temporary registry-key cleanup. Startup regression passes 41/41, the combined group 79/79, and 225 portable samples pass. No rendered startup or isolated codec-time improvement is claimed. See [evidence](tools/performance/baseline-startup-writes.json).

#### F21. Publishing supplies deferred compiled-regex sequences per file
**Impact:** Two Select pipelines defer regex construction and are passed into the matcher for each asset file; re-enumeration would repeatedly compile the same user patterns.
**Files:** source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/PublishModDialogViewModel.cs:247, source/Reloaded.Mod.Launcher.Lib/Models/ViewModel/Dialog/PublishModDialogViewModel.cs:251.
**Fix:** Materialize each compiled pattern list once per operation; verify matcher enumeration and add an appropriate timeout policy.
**Startup:** No; publishing large mods only.
**Caveat:** Matcher implementation is external and was not inspected. This is a bounded follow-up candidate, not a measured compilation count or confirmed startup bottleneck. Runtime patterns cannot be replaced with GeneratedRegex.

**F21 preview resolution:** The actual exclusion-preview model now compiles its regex arrays once per scan. Ten fresh native processes validate the same225excluded relative paths out of252owned files, including include overrides and nested paths. Five-process medians fall from344.9 to4.43ms and7.60MB to350KB allocation. Existing combined cases pass81/81, WPF builds and all225portable baseline samples pass. This measures the real preview helper, excluding fixture setup and dialog rendering; it does not measure archive publishing or uploads. All patterns now validate before matching. See [evidence](tools/performance/baseline-publish-preview.json).

**Real-install follow-up:** The user-confirmed backed-up installation contains47configs (46uniqueIDs),5582files and14.7GB across P5R/P3R plus frameworks. Five fresh processes per variant produce identical excluded sets for all47configs. Aggregate preview medians are8.21s→2.86s on nativeWindows (RDP-backed filesystem) and5.30s→0.16s underWine; native allocations fall84.8MB→6.0MB and Wine allocations86.0MB→7.38MB. Original file metadata/config hashes remain unchanged. Wine uses the same real data directly; absolute platform timings are not comparable because filesystem transport differs. These are exclusion-list computations, not rendered UI or game timings. See [real-data evidence](tools/performance/baseline-real-install-preview.json).

**Client request-volume follow-up (offline):** User-requested download profiling exposed a fallback amplification path:500items triggers11pages across3categories (33concurrent API requests), and the next page overlaps prior results. Mocked HTTP reproduces this without live traffic. The client now uses50items/page; the provider fixes whole-page math, bounds API/metadata work to4each, propagates cancellation and cancels queued work after failures/429. Six cases pass in five fresh native processes (30/30), plus81combined and55startup; both shipping targets/WPF build and225portable samples pass. Public advisory-helper signatures/legacy error contract are retained. API/metadata limits are separate, and live server behavior remains to be observed. The first429test found a semaphore/cancellation race and is retained with its correction. See [offline request evidence](tools/performance/baseline-gamebanana-requests.json).

### Low

#### F22. Publish/rendering/runtime choices remain hypotheses
**Impact:** Launcher publishing lacks R2R while the loader enables it; Windows Desktop dependency, runtime XAML, DPI and transparent chrome may affect startup/rendering and Linux portability.
**Files:** source/Publish.ps1:65, source/Publish.ps1:72, source/Reloaded.Mod.Loader/Reloaded.Mod.Loader.csproj:9, source/Reloaded.Mod.Launcher/App.xaml.cs:82.
**Fix:** Separately compare matched R2R publishes and opaque/DPI-aware windows under Windows/Wine; inventory mod desktop-framework requirements before changing them.
**Startup:** Launcher render/startup and loader hosting.
**Caveat:** Native Windows WPF event timings, 96/144-DPI captures, and matched loader IL/R2R publishes are now recorded below. Wine rendering, opaque-window comparisons, JIT counts and supported-framework migration remain unmeasured. Do not infer “100 assemblies JIT” or guaranteed faster opaque windows from the source alone.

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

## Further native Windows validation (2026-12-08)

Raw results: [matched publishes and official injected startup](tools/performance/baseline-windows-remaining.json),
[selected existing tests and isolated reruns](tools/performance/baseline-windows-unit.json).
Same WinBoat Windows 11 build 26200, two vCPUs and 4 GiB VM allocation; private Core/Desktop runtime
9.0.23, local NTFS scratch. No production source changes or system-wide runtime installations.
The official [1.31.0 release](https://github.com/Reloaded-Project/Reloaded-II/releases/tag/1.31.0)
ZIP SHA256 is `c893da3ba8596d9266826bd5ca8aacd25fe3b53d09314324ab65c7b618a05f8c`.
Input bundle/source hashes and Hooks 1.16.3/VC source provenance are retained in the raw manifest.

### Matched loader IL versus ReadyToRun

Both full publishes use the production RobustILLink settings, win-x64, and the same runtime and host.
Only PublishReadyToRun differs. Managed-native headers verify RTR code is present in the R2R publish
and the official loader, and absent in the IL variant; actual native/JIT method usage was not traced.
Five fresh processes per variant/case, one discarded child, alternating variant order: **90 recorded samples**.
Metadata fixtures, with 20% export mods in mixed cases; fixture DLLs remain IL in both treatments.
Timed work is Loader.LoadForCurrentProcess, excluding injection, EntryPoint and real asset processing.

| Mods | Case | IL median [min–max], ms | R2R median [min–max], ms |
|---:|---|---:|---:|
| 50 | loader-assets | 38.599 [38.167–54.953] | 30.677 [30.318–35.033] |
| 50 | loader-mixed-cached | 344.894 [319.834–396.226] | 319.236 [310.194–369.054] |
| 50 | loader-mixed-fresh | 379.512 [371.007–391.044] | 358.006 [351.140–370.855] |
| 200 | loader-assets | 63.106 [58.650–67.481] | 51.440 [50.312–55.307] |
| 200 | loader-mixed-cached | 1161.267 [1144.199–1183.244] | 1160.966 [1155.935–1166.361] |
| 200 | loader-mixed-fresh | 1457.840 [1371.111–1903.413] | 1374.629 [1342.341–1574.937] |
| 500 | loader-assets | 113.312 [110.598–120.657] | 96.517 [94.959–104.262] |
| 500 | loader-mixed-cached | 2832.401 [2794.310–3005.356] | 2861.152 [2681.495–2948.396] |
| 500 | loader-mixed-fresh | 3485.727 [3373.890–3516.758] | 3479.146 [3359.642–3544.354] |

The assets-only cases improve by roughly 8–17 ms. At 500 mixed mods, cached medians are 2832/2861 ms
and fresh medians 3486/3479 ms, with overlapping ranges. This does not support treating R2R alone as
an answer to large-mod startup. Both variants still observe 400 plain and 201 export assembly loads
at N=500; changing the publish does not eliminate the repeated export-loading path.

### Official bootstrapper and timeout behavior

The official native bootstrapper successfully hosted the private runtime, loaded the real Hooks mod,
and entered the synthetic slow mod's Start. The primary thread was observed suspended at 52.8 ms.
The injector's timeout UI was recorded at **30253.2 ms** and automatically acknowledged by the harness;
the native fixture then printed **Hello World!** and was observed exited at **30255.5 ms**. The 32-second
Start had begun but its completion marker was absent, and the initialized mapping flag was never seen.

This reproduces F01 through the real create-suspended/injection/bootstrapper path. It also establishes
that the timeout error dialog can hold the game suspended until acknowledgment. Do not describe the
resume as unconditional at exactly 30 seconds in an unattended GUI. The fixture exits between 16 ms
polls, so `resumedAtMs=null` and `resumedBeforeCompletion=false` mean no running-thread state was sampled;
`exitedBeforeCompletion`, stdout, the timeout callback and loader log supply the evidence. This is
not a measurement of Femc's assets, the ASI/DRM path, or a proposed fix's cancel/failure policy.

### Existing loader, configuration and updater tests

The selected existing suite ran on .NET 9.0.23 using Microsoft TestPlatform 17.11.1:
- Loader/IO/native-configuration group: **59 passed, 1 failed** (60 total).
- Local updater group: **3 passed**, including applying the supplied local package and checking its version.
- The failed `LnlServerHost.LoadMod` test passed **three of three** isolated fresh-process reruns
  (178–257 ms test durations). The original failure waited 20 seconds, then found no matching loaded mod.

Keep the combined-run failure visible. It is consistent with a timing/order-sensitive test or product
interaction; the cause is unproven. The fixture does not dispose its client/server, which is a source
lead, not a demonstrated cause. (**Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.) Passing local package updates does not validate the external self-updater,
remote providers, cancellation, rollback, or the user's failed-update scenario. Remote provider and
publish/download tests were deliberately outside this local suite.

The test build passed with eight existing warnings and no errors after setting a workspace-local
RELOADEDIIMODS output property. Before that correction, an unset property directed Server-mod output
at `/Reloaded.Utils.Server` and the build was denied. Initial launch-probe collection also failed on
reading a discovered process's exit code and then an actively written log; both harness issues were
corrected before retaining the successful reproduction. No production workaround was applied.

### WPF startup, transitions and display scaling

Corrected raw results: [baseline-windows-ui.json](tools/performance/baseline-windows-ui.json).
The untouched official launcher ran with a startup observation hook, an owned configuration containing
N synthetic mods plus the real Hooks mod, and a private runtime. Its system-prerequisite warning was
recorded and closed normally; no Download action ran. The first smoke left that warning open and
correctly did not reach the main page within 40 seconds.

| DPI | Synthetic mods | Network condition | First MainWindow ContentRendered, ms | BasePage transition complete + idle, ms |
|---:|---:|---|---:|---:|
| 96 | 50 | normal | 2705.8 | 3791.4 |
| 96 | 50 | unreachable-proxy | 684.4 | 1309.2 |
| 96 | 200 | normal | 772.3 | 1343.3 |
| 96 | 200 | unreachable-proxy | 680.0 | 1357.3 |
| 96 | 500 | normal | 781.5 | 1424.6 |
| 96 | 500 | unreachable-proxy | 733.1 | 1385.0 |
| 144 | 50 | normal | 2033.8 | 3179.4 |
| 144 | 50 | unreachable-proxy | 657.6 | 1318.2 |

These are single observations in sequential runs. Cache/profile/VM scheduling differences are not
controlled well enough to compare network-condition speed or derive mod-count scaling. The Base page
shows Settings; an interactive selected-game mod list was not driven here. The earlier full run used
a Base model-notification ContextIdle callback; inspecting its screenshot showed the splash still
visible. That milestone and its `allMainPagesReached` field are superseded by the corrected hook,
which waits for BasePage's actual AnimateInFinished event and then ContextIdle. The initial raw data
is retained with this caveat; its loader benchmarks and injection proof are unaffected.

The 150% RDP request produced actual WPF **144 DPI** and 1050×750-pixel captures for a 700×500-DIP
window, versus 700×500 pixels at 96 DPI. Captures show readable scaling on native Windows and
horizontally clipped settings buttons at the minimum window size. They do not establish Wine/Proton
behavior, multi-monitor transitions, physical scanout latency or the benefit of an opaque window.
First-window capture occurs after its render-event timestamp and can perturb subsequent milestones.

A separate 50-mod startup used an enabled outbound Block rule scoped to the temporary launcher
executable, verified in Windows Firewall's ActiveStore with all profiles enabled. MainWindow's
ContentRendered occurred at **2281.1 ms**; the completed BasePage milestone occurred at **3230.6 ms**.
The exact rule was removed afterward. This exercises process-specific blocking rather than a failed
proxy or disconnected adapter; it does not prove that every background request had finished, or
explain the upstream network-freeze reports. Two earlier setup attempts stopped before launching
because rule validation failed. A diagnostic with an existing fixture at a canonical long path
established an active rule; the launcher case then passed using that path form. Their failures and
cleanup results remain in the raw data.

Rendered examples: [96 DPI](tools/performance/screenshots/winboat-settings-96dpi.png),
[144 DPI](tools/performance/screenshots/winboat-settings-144dpi.png).

## Persona 3 Reload / Femc integration follow-up

**Scope:** Femc is an asset-heavy workload for stressing Reloaded-II. Its gameplay,
menu correctness, save/load behavior and other mod defects are outside this
project. The PR setup below made the workload usable; further mod validation is
not an acceptance gate for loader work.

Tested Steam Persona 3 Reload build **22672075**, official Reloaded-II **1.31.0**,
and Femc **2.7.0** with its resolved **22-mod** closure on CachyOS Proton 11.
The game and Proton prefix were independently copied into ignored artifacts.
Existing ReShade, UE4SS and loose mod overlays were removed from the copy before
the clean trials. The original installation's **980 files** retained their sizes
and timestamps; five key binary hashes also matched. Its prefix retained the
CachyOS 10 version. Normal Steam shader-cache activity still occurred.

The test copy uses Ultimate ASI Loader **10.1.2**, the official bootstrapper and
Windows .NET **9.0.10**. Explicit Windows `DOTNET_ROOT` values avoid the inherited
Linux runtime path. Early diagnostics changed both ASI proxy and runtime settings,
so they do not isolate the cause of initial pre-CLR stalls. A preliminary vanilla
run retained loose pak folders and is not a pristine baseline.

| Single trial | Loader initialization | Observed result |
|---|---:|---|
| Essentials only, 6 mods | 349 ms | Main menu reached; no new crash over 126 s. |
| Stable Femc, title-menu option enabled | 4,436 ms | Main-menu crash, game-reported uptime 32 s. |
| Stable Femc, UE4SS cache disabled | 4,503 ms | Same main-menu write access violation at 60 s. |
| Stable Femc, Wine builtin DXGI | 4,461 ms | Different renderer crash; override reverted. |
| Stable Femc, title-menu option disabled | 4,447 ms | Main menu confirmed visually and by owner; no new crash over 418 s. |
| Femc PR #448, title-menu option enabled | 4,418 ms | Main menu with pink highlight confirmed; no new crash over 214 s. |

These are diagnostic runs, not timing distributions or a speed comparison.
The menu crashes occurred **after successful initialization**, below the 30-second
loader timeout, and do not reproduce F01's timeout mechanism. `EnableTitleMenu=false`
omits both `TitleMenu` and `DifficultySelection`; separate pink assets remain.
The workaround screenshot shows a blue selection highlight.

The owner identified [Femc PR #448](https://github.com/MadMax1960/Femc-Reloaded-Project/pull/448),
which replaces the implicated title-menu managed color callbacks and changes other
Linux UI hooks. Built pinned head **f663655a2f1e607fd6f7e2d67e3caea3596b948a** in
Release: **0 errors, 357 warnings**. The PR was open with no reported CI checks.
Its read-only patch-site checks passed against this game executable. Its native
color test passed **36,864 executions** using explicit host .NET 10 roll-forward;
the initial attempt failed because host .NET 9 was absent. The game still uses
Windows .NET 9.

Deployed the built IL/dependency DLLs onto stable 2.7.0 assets in the test copy,
retaining the canonical mod ID and backing up replaced files/settings outside Mods.
Cleared R2R paths so the old release DLL could not be selected. Re-enabled
`EnableTitleMenu=true`; kept `DeckCompatibilitySwitch=true`, UE4SS cache enabled
and default DXGI. Logs confirm both title/difficulty modules registered. Visually
verified the actual New Game / Load Game / Config menu with its pink selection
bar, and the owner confirmed it works. This supports the PR as a fix for this
menu failure. The working PR game is left open.

Evidence: [sanitized results](tools/performance/baseline-p3r-femc.json),
[component-disabled menu](tools/performance/screenshots/p3r-femc-menu-component-disabled.jpg),
[PR menu](tools/performance/screenshots/p3r-femc-pr448-menu.jpg), and
[launch procedure](tools/performance/README.md#persona-3-reload--femc-integration).
Game files, copied prefix, saves, raw crash reports/logs, downloads and build
outputs remain private ignored artifacts. Broader mod behavior is outside scope.
A real game/mod asset initialization longer than 30 seconds remains unmeasured.

### Loader stress timing breakdown

Extracted the official loader's existing timers without modifying production
code or repeating gameplay tests. In the 22-mod PR workload, `Create Loader` took
**36 ms**, asynchronous hook setup **124 ms**, and `Loading Mods (Total)`
**4,360 ms**, within **4,418 ms** total initialization. The 21 per-mod timers
inside that region sum to **2,489 ms**, including **1,711 ms** preparing/starting
Femc. Shared Hooks is prepared separately before the region. Its asynchronous
setup overlaps other work and must not be added to the wall-clock total.

The remaining **1,871 ms** inside `Loading Mods (Total)` needs attribution. It
includes discovery/dependency work and synchronous final initialized callbacks,
which may perform mod asset work; it is **not** proven loader-only overhead.
The Essentials diagnostic logged 282 ms in that region, with 226 ms in its five
per-mod timers and 56 ms remaining. These different workloads are descriptive
single runs, not a controlled before/after comparison.

`Total Loader Initialization` excludes bootstrapper/CoreCLR startup and the forced
GC performed after the initialized signal. Whole-game scope memory likewise
includes game, graphics, Proton and mod allocations and is not loader-only memory.
The diagnostic captures below attribute that region and observe readiness/GC
separately. The saved breakdowns include timer semantics and source
log hashes; `tools/performance/summarize-p3r.py` reproduces the extraction.

### Diagnostic startup attribution

Built a separate Release `win-x64` ReadyToRun loader publish with the existing
RobustILLink trimming settings. Instrumentation exists only in a source snapshot;
the three production files' original hashes are unchanged, and regenerating the
snapshot reproduced the instrumented hashes. Added spans around loader stages,
individual initialized callbacks, plugin-context loading, the initialized signal
and the following GC region. Events are buffered and written after measured work.
The callback probe invokes the original multicast delegates individually in the
same order and still stops on an exception.

Five fresh-process captures used the unchanged 22-mod Femc workload and Windows
.NET **9.0.10**. Runs were successive; filesystem/component caches were not reset.
All completed initialization. These instrumented runs attribute time; they are not
a speed comparison against the official publish. The first capture was manual;
four later captures also sampled host resources every 100 ms.

| Stage | Median | Range across five captures |
|---|---:|---:|
| Discover application mods | 3.36 ms | 3.28–4.81 ms |
| Resolve/sort application dependencies | 0.11 ms | 0.10–0.15 ms |
| Final initialized callbacks, total | 1,869.7 ms | 1,642.1–1,940.2 ms |
| Signature-scan completion callback | 928.1 ms | 919.8–947.2 ms |
| IO Store emulator callback | 914.0 ms | 675.9–946.1 ms |
| Managed entry to initialized signal | 4,446.2 ms | 4,032.4–4,607.0 ms |
| Post-signal GC region | 44.9 ms | 40.0–46.8 ms |

The two large callbacks account for most of the previously unattributed region.
Their elapsed time can include waiting for concurrent work; these are not exclusive
CPU samples. Preparing/starting application mods separately took 2.32–2.63 seconds.
Discovery and dependency bookkeeping are small in this installed 22-mod set;
that does not negate the measured 50/200/500-mod scaling findings. The timeout
correctness issue remains independent: this workload still initializes below 30 s.

Managed allocation increased by approximately **147–149 MiB** between entry and
work completion, including instrumentation and concurrent mod activity. Native
game/graphics/Proton allocations are excluded from that managed counter. Four
host captures observed approximately **684–694 MiB** peak game-process RSS in the
short startup window. Whole-scope peaks ranged **1.06–2.95 GiB**, including other
processes and cgroup memory accounting; neither is loader-only memory usage.
No native/JIT stack-sampling trace or memory-leak conclusion is implied.

Collection corrections: closely spaced trials initially made the log matcher
select two candidates; it now ends the matching window at the next launch.
Immediate scope shutdown also dropped final asynchronous log lines in two runs.
Their completed diagnostic spans are retained with an explicit timing-source
label; missing ordinary log totals are not invented. The driver now waits 1.2 s
outside the trace/resource window, and a further capture retained the normal
initialization-total line. All five captures remain in the results.

The official loader path is restored and all capture scopes are stopped. No mod
gameplay checks or production fixes were made. Evidence and per-run ranges:
[loader profile baseline](tools/performance/baseline-p3r-loader-profile.json).
The diagnostic publisher, capture driver and extractor are documented in the
[performance README](tools/performance/README.md#loader-startup-attribution).

## Phase 1.1 implementation and validation

`codex/fix-loader-readiness` fixes the initialization/resume contract without
changing the native bootstrapper, mod interface or existing mapping offsets.
`LoaderSetupTimeout` now triggers a still-loading notice. A newly created
application remains suspended until ready or explicitly deferred; failure and
cancellation stop that owned process. Injection into an already-running process
only cancels its readiness wait. The WPF progress dialog runs work off the UI
thread and was exercised through its normal completion and close/cancel paths.

The corrected final Windows matrix passed **12/12** cases. Its owned 32-second
mod stayed suspended beyond 30 seconds, completed, then ran the native fixture.
Managed failure, process exit, missing bootstrapper, cancellation, old/new
protocols, explicit deferred startup and both UI paths passed. A real asynchronous
termination race found during validation was corrected; pending termination no
longer turns a successful cancellation into an access-denied error. The runner
left zero owned processes, profiles or local caches.

New Windows tests passed **15/15**, including 2000 mapping probe/open/close cycles
without forced GC. The existing regression groups were **not clean**: 59/60
loader/IO tests passed; `LnlServerHost.LoadedModsCount` failed in the combined
group, then passed alone. The local updater group crashed while snapshotting a
dictionary on a watcher thread; its three tests passed separately. Watcher code
is unchanged. Preserve those failures for the later watcher/test-lifetime work;
isolated passes do not establish a clean combined run.

**Later fixture correction:** The same `LoadedModsCount` 20-second timeout recurred during connectivity validation. The loopback fixture now awaits the asynchronous connection before sending, keeps the request timeout unchanged, and disposes both hosts before the loader and profile. Three complete corrected-fixture runs pass 79/79 each, followed by 22/22 connectivity/startup cases, with profile/cache cleanup. This supports the fixture correction; historical failures remain recorded and no production messaging-library race fix is claimed. See [evidence](tools/performance/baseline-loopback-fixture.json).

The Linux baseline rerun completed **45 cases × five samples = 225 measurements**.
Some other host/VM work overlapped, so these are a functional rerun rather than a
controlled speed comparison. The fixed loader also completed the owned P3R/Femc
22-mod workload under Proton/.NET 9.0.10 in **4424 ms**, with the following GC
region measured separately at **40 ms**. The original owned loader path was
restored afterward; mod gameplay was outside scope.

Evidence: [sanitized baseline](tools/performance/baseline-readiness.json),
[contract, limits and reproduction](tools/performance/READINESS.md), and
[rendered still-loading dialog](tools/performance/screenshots/loader-still-loading.png).
Limits include legacy loaders' lack of distinct failure reporting, no managed
status for some pre-CLR/bootstrapper failures, synthetic rather than real DRM
deferred-path coverage, and no x86 runtime matrix or real >30-second asset load.
The next item, F04 installer reliability, is completed below on its own branch.

## F04 runtime-installer implementation and validation

`codex/fix-runtime-installation` fixes the reproduced null-callback failure and
the download/install completion contract. The bounded producer/consumer pipeline
keeps download/install overlap, observes both workers, rejects incomplete or failed
HTTP downloads, and propagates installer failures. Each invocation owns a unique
temporary subdirectory; cleanup waits until its operations stop and preserves
unrelated caller files. Progress is finite and monotonic. Update failures restore
the retry state, detach the update event handler and reach the existing error UI.

The final isolated suite passed **28/28 on Linux** (.NET 10.0.14 roll-forward) and
**28/28 on native WinBoat Windows** (private .NET 9.0.23). Cases cover empty/null
callbacks, success and failing exit codes, producer/consumer failures, cancellation,
partial downloads, HTTP errors and body timeout, unknown length, file URLs, actual
loopback HTTP, and owned child-process completion. The child is a harmless fixture;
the test factory disables elevation. No system runtime was installed. Windows left
zero owned processes or worker directories and removed its scratch directory.
The first Windows attempt stopped before tests because of a legacy extraction path
limit; shortening the harness scratch path fixed it. Launcher and both Installer.Lib
target frameworks build successfully with existing warnings.

The Linux baseline rerun passed **45 cases × five samples = 225 measurements**.
The empty/null-callback probe now completes (`resultCount=0`); the original baseline
recorded `NullReferenceException`. The missing-file probe still exceeds its two-second
bound, as expected before the next IO fix. These runs establish behavior, not an
installer speed improvement. The broader watcher/loopback regression failures recorded
in Phase 1.1 remain unresolved; this isolated suite does not supersede them.
**Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.

Cancellation stops pending work and downloads; an already-started installer is allowed
to finish before cancellation returns. Exit codes 0, 1641 and 3010 are accepted vendor
success results; reboot handling and post-reboot availability are not redesigned.
The external updater's replacement/rollback, the synchronous self-update callback
boundary, in-flight dependency discovery and x86 execution remain outside this fix.
Source/binary hashes, per-case outcomes and baseline rows are in the
[sanitized results](tools/performance/baseline-runtime-install.json).

## Phase 1.4 bounded IO and fail-fast JSON validation

`codex/fix-bounded-config-io` completes F02/F03. Sharing/lock failures get bounded,
cancellable retries; missing/access/other permanent errors fail immediately. JSON
is parsed once, and discovery retains valid configs while reporting each skipped
path/error. Cancellation throws instead of returning a partial config list, null
stream or apparent move success. Existing method signatures remain available with
additive cancellation overloads. Recursive Unix directory calls now retain the
requested recursion policy. Shipping target frameworks, packages and config schemas
are unchanged.

Writes preserve the existing same-directory temporary-file/rename sequence, clean
up owned temporary files on failure and propagate cancellation. `CreateNew` and an
ownership flag prevent cleanup from deleting a colliding file this call did not
create. Native Windows tests verify source sharing retries, cancellation/release,
timeout, and original-file preservation. Replacing an open destination returned
access denied in the tested Windows cases and correctly fails immediately. The
initial Windows suite had four incorrect retry expectations and one path-separator
comparison failure per target; those test expectations were corrected, not counted
as passing. A test-host System.Text.Json version mismatch for the legacy target was
also corrected without changing shipping dependencies.

The final isolated suite passed **35 portable cases per IO target on Linux**, with
four Windows-only theories explicitly skipped, and **43/43 cases per target on
native Windows**, with no skips. Both `net7.0` and `net5.0` compiled IO branches ran
on the host's .NET 10.0.14 and private Windows .NET 9.0.23 respectively; old runtime
versions themselves were not tested. These cases include malformed/type/null JSON,
one converter invocation on failure, generated/reflection round trips, sanitization,
missing/default/denied files, bounded sharing waits, cancellation during discovery
and serialization, diagnostic observer isolation, and temporary/original-file
preservation. Windows left zero owned processes or test directories and removed its
scratch tree. Linux left zero owned test roots. Loader x64/x86 and launcher x64
Release builds succeeded with existing warnings.

The final Linux baseline passed **45 cases × five samples = 225 measurements**.
Before values below come from the preceding F04 rerun on the same host/runtime and
fixture method; its IO parser/retry code was unchanged. Each malformed fixture has
one extra invalid config. The result demonstrates removal of blind backoffs, not a
full-game startup speedup. VM/build work overlapped parts of this rerun; do not
attribute unrelated small timing differences to this change.

| Mods | One scan before / after (median ms) | Two scans before / after (median ms) |
|---:|---:|---:|
| 50 | 2029.1 / 23.4 | 4053.1 / 28.0 |
| 200 | 2031.1 / 20.4 | 4059.2 / 28.4 |
| 500 | 2035.6 / 25.5 | 4070.1 / 34.7 |

The missing-open probe previously exceeded two seconds; it now records the expected
`FileNotFoundException` in **2.45 ms**. F04's empty/null-callback installer probe still
passes. [Sanitized results](tools/performance/baseline-bounded-io.json) include hashes,
per-case outcomes, cleanup, ranges, all baseline rows and corrected failure history.
[Reproduction and contract](tools/performance/README.md#phase-14-bounded-io-and-fail-fast-json)
describe intentional behavior changes and limits. In particular, the retry budget
cannot interrupt a single hung OS filesystem call, cleanup is best effort, and
cancellation cannot undo a committed rename. macOS, network filesystems, new
crash-durability guarantees and rendered launcher-error dialogs were not tested.
The diagnostic delivery is tested; UI/logger subscriptions were build-checked.
The earlier broader combined watcher/loopback regression failures remain unresolved.
**Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.

## Revised Phase 1 order

Keep a separate branch per item. This is the Phase 1 severity/frequency order informed by the Linux and Windows baselines.

| Order | Plan item | Evidence / acceptance gate |
|---:|---|---|
| 1 | 1.1 readiness/cancel/failure + mapping ownership — completed | Corrected final 12-case native matrix and 15 new unit cases passed; broader regression failures and real DRM coverage limits remain recorded above. |
| 2 | Narrow updater reliability item (F04) — completed | Final 28/28 isolated cases passed on Linux and Windows with controlled downloads and harmless owned installers. |
| 3 | 1.4 bounded IO and fail-fast JSON — completed | Both shipping IO targets: Linux 35 portable cases each, Windows 43/43 each; 225 baseline samples passed. Malformed-file backoffs removed; cancellation and original-file preservation verified. |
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

Completed Phase 0 checks (later implementation results are recorded above):
- Linux Release x64 harness build and original 45 cases × five measured samples.
- Native Windows self-contained test publishes, with existing NU1603/unsupported-TFM warnings and no errors on the corrected build.
- Corrected Windows smoke: all 13 cases, actual mod Start validation and list rebuild counts.
- Windows full suite: all 66 cases × five measured samples, plus one discarded process per case.
- Matched trimmed loader IL/R2R publishes: 18 rows × five measured samples, with validated counts/medians.
- Official bootstrapper/EntryPoint + synthetic 32-second mod startup: timeout resumes/exits before completion after error acknowledgment.
- Corrected GUI transition probes: six normal/proxy cases at 96 DPI, two at 144 DPI, and one scoped outbound-block case reached BasePage after its entry animation, with rendered captures inspected.
- Selected existing Windows tests: 62/63 initially passed; the one failed loopback LoadMod test passed 3/3 isolated reruns. This is not a clean combined-suite pass.
- Windows mapped-handle and null-callback installer probes; those probes did not download or install runtimes.
- Corrected UI/launch fixture and runner source hashes verified against the executed outbound-test manifest; earlier instrumentation is retained with its caveats. Production source was unchanged at that Phase 0 checkpoint.
- Final guest inventory verified: zero owned processes/scratch directories/firewall rules, absent roaming/local profiles and association keys, null user RELOADEDIIMODS, and no system .NET/VC DLL installation. Raw inventory is retained in baseline-windows-ui.json.

Failed checks, corrected or superseded:
- Before reboot, Docker failed NAT rule initialization. After reboot, Docker/WinBoat inventory and authenticated Windows execution succeeded.
- Initial new test-host compilation missed System.IO imports and an IoC alias; corrected before successful builds.
- First Windows smoke failed because the test host duplicated IoC's LoaderConfig registration. The harness was corrected; the next smoke and full suite passed.
- The prior sandbox-only systemd bus check needed approved outside-sandbox execution.
- Initial launch-probe exit-code/log sharing collection, premature GUI readiness milestone and outbound-rule setup checks were corrected; superseded raw UI fields are explicitly labeled.
- The combined-run loopback LoadMod failure remains unresolved despite three isolated passes.
  **Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.

Not run / remaining measurements:
- A real >30-second game/mod asset workload and real DRM deferred-startup validation. Synthetic process exit/failure/cancel contracts were subsequently tested in Phase 1.1; the owned P3R/ASI path was also exercised as recorded above.
- Native/JIT stack-sampling traces and deeper asset-library internals; top-level real-workload loader/callback/GC attribution and the matched loader-publish timing are complete.
- Wine first paint/DPI, opaque-window comparisons, selected-game interaction/configurator CanExecute, and external self-update/rollback.
- Remote provider/download/publish tests; only the selected local Windows suite above ran.

Phase 1.1's ready/failure/cancel/exit contract and mapping ownership are implemented
and validated as described above. Keep the noted regression failures and real DRM
coverage limitation visible. F04 and Phase 1.4 are also implemented and validated above. Next use
a separate branch for 1.7 config snapshots, refresh batching and UI ownership.
The default Wine prefix was not used or changed.

Claude's latest execution-order section is authoritative for subsequent work: finish Phase 0, then
Phase 1 (including deletion safety in Launcher.Lib and only cheap WPF DPI/rendering relief), library
fixes, .NET migration, updater redesign, and the platform layer/custom-configurator helpers. The
Avalonia UI rewrite comes last. Re-run the relevant baselines after each preceding step. Preserve
existing mod compatibility and verify runtime support dates before selecting a migration target. Check the
plan's upstream issue/PR references before each fix and avoid duplicating existing contributions.

| Severity | Count | Top issue |
|---|---:|---|
| Critical (original assessment) | 2 | F01 addressed in Phase 1.1; F02 addressed in Phase 1.4 |
| High (original assessment) | 9 | F03/F04 addressed; refresh rebuild storm and repeated loader/startup work remain |
| Medium | 10 | Conditional source findings; F21 remains an external-matcher follow-up candidate |
| Low | 1 | Deployment/rendering hypotheses |

These are AI-assisted findings, not a deterministic proof of complete coverage. Source-confirmed risks,
measured behavior and unverified candidates are labeled separately; validate changes with relevant
benchmarks and human review before shipping.

### Live client follow-up: overlapping index downloads

The isolated real-install Wine client issued five logical HTTP calls for the same index within about 15 ms when providers were created. `Index.Utility.Web` now shares in-flight remote bytes per URI and deserializes independent mutable models for each reader. Completed requests are removed, retaining HTTP cache freshness and failure recovery. Three fresh native Windows processes passed all five offline concurrency/lifetime cases; the six GameBanana request tests and 81 loader regressions passed. Both update targets and the instrumented WPF client built. See `tools/performance/baseline-index-downloads.json`. These early live runs were stopped at observation limits; logical HTTP events include cache operations and do not establish server traffic or total startup gains.

### Live Wine client catalog, preview and download profiling

Two complete rendered-client runs installed six additional packages in the owned copy: four small P5R/P3R mods, then two archives with 7,746,956 and 7,531,674 measured body bytes. The original backup retained all 5,879 file size/mtime entries and 49 configuration hashes. The small-mod run recorded 29 logical HTTP requests, 33 header-send attempts, all final statuses 200, no failures/retries/rate limiting; its client CPU was 8.34 s and sampled peak working set 609 MB over 36.8 s including deliberate observation delays. The larger pass used warm caches and a different workload, so its 7.35 CPU seconds/540 MB peak are observations, not a before/after improvement. Transfer took 3.61/1.75 s; extraction 184/188 ms. Render/catalog/preview work dominated CPU relative to archive extraction in these samples.

A stopped early run exposed unnecessary NuGet fallback while its preferred index was initializing: 182 logical operations to the NuGet host and peak logical concurrency 176; only 11 header-send attempts had occurred before stop, so these are not server-hit counts. Searches now await initialization with caller cancellation, retaining fallback on unsupported/failed indexes. Three fresh Windows groups passed five readiness cases each, plus 11 request and 81 loader regressions. Completed live runs made no NuGet fallback catalog calls. Actual fallback metadata fan-out when an index is unavailable remains a separate follow-up. HTTP cache hits count as logical operations; redirects increase wire attempts. Query contents are hashed in a diagnostic process only. See `tools/performance/baseline-wine-client-resources.json` for exact stages, limits, failed diagnostic attempts, and the runtime telemetry reference.

### Fallback NuGet metadata concurrency and cancellation

A matched loopback-only workload (three providers, 36 results, 145 metadata operations, 73 wire requests) reached 144 simultaneous metadata operations in the original implementation and four with the shared limiter. Completed metadata and request totals are unchanged; this reduces bursts, not required work. Cancellation now reaches app-filtered paging and every metadata stage, including optional background enrichment after results return. Existing five-argument API and worker scheduling are retained. Final validation: portable 8/8; three fresh native Windows processes 8/8 each, 16 request and 81 loader regressions. No third-party server was load-tested. The limit covers operations, not a universal cap on nested third-party HTTP requests. See `tools/performance/baseline-nuget-fallback.json`.

### F13 startup collection policy measurement

Six balanced fresh owned P3R/Femc processes compared identical current-source ReadyToRun loaders with and without forced startup GC. The post-readiness GC region median fell from 43.4586 ms to 0.0392 ms; the normal-policy median managed heap at 30 seconds rose from 46,166,696 to 60,795,984 bytes (+14,629,288 bytes). The change removes fabricated maximum memory pressure and forced startup compaction from the ASI return path; unload collections are retained. Whole initialization, game FPS and first paint are not attributed to this change. See `tools/performance/baseline-startup-gc.json` for all captures and caveats.

Compatibility checks alongside F13: `Console(bool enabled, ...)` already returns before allocation when `ShowConsole=false`; the Wine allocator special case does not override that setting. Console defaults and synchronous logging contracts remain unchanged. The WindowsDesktop reference is retained for WinForms/WPF mods and configurators rather than removed based only on the loader's own MessageBox usage. Native loader/readiness/unload regressions passed 81/81 after the policy change.

### F14 conditional Steam manifest discovery

When a valid SteamAppId hint and an exact enclosing `steamapps/common/<game>` directory agree with the nearby manifest appid/installdir, one bounded manifest snapshot replaces eager parsing of every installed manifest. Unsupported/missing/mismatched hints retain the established scan; successful identity is reused by the zero-appid callback, while misses can recover later. Hook and initial appid-file timing are unchanged. Native Windows tests passed 15/15 identity/fallback/file-lifetime cases and 81/81 loader regressions. Controlled warm-cache 50/200/500-manifest scan measurements are in `tools/performance/baseline-steam-discovery.json`; the owned P3R copy lies outside a Steam library, so no game-startup improvement is claimed for that copy.

### F10 remaining mod protocol frontend

The active asynchronous command-line handler now awaits mod downloads and dependency resolution rather than invoking the blocking compatibility path. Catalogs are constructed through the existing worker setup, and before/after installed-ID snapshots validate newly installed mods; previously both snapshots were taken after the download. Closing progress or returning an empty cancelled download does not show success. The public synchronous command-line entry point is retained. Native lifecycle tests passed 6/6 with harmless packages, plus 55 startup and 81 loader regressions; WPF builds passed. No full rendered CLI import or runtime installation is claimed. See `tools/performance/baseline-protocol-mod.json`.

### F10 updater runtime prerequisite dispatch

The updater handoff now runs on a worker. Its synchronous apply hook waits for prerequisite detection/installation there, posting only the explanatory dialog to the dispatcher. This preserves the library event ordering contract while avoiding runtime install waits inside a UI callback. Four harmless native component tests verified dispatcher heartbeats, ordered completion, no-op behavior and failure cleanup; 61 startup and 81 loader regressions passed, as did the WPF build. No real runtime installation/update handoff was performed. See `tools/performance/baseline-update-runtime-dispatch.json`.

### F15 bounded cached asynchronous image previews

Active mod/app/pack views now decode on workers, publish frozen results on their owner dispatcher and discard superseded/unloaded work. A32MiB estimated retained-image cache keys local images/icons by file metadata and remote/pack images by content hash and size. Large portrait/landscape images stay within the requested edge without upscaling; captioned pack previews preserve BitmapImage compatibility without retaining a full-size converted BMP. Remote preview page disposal cancels image work. Existing synchronous converter/helper signatures remain for compatibility.

Native checks passed16 cache/STA dispatcher/pack cases, plus65 startup and81 loader regressions. In separate fresh decode processes, the4096x3072 fixture's calculated pixel payload fell50,331,648->786,432 bytes. Cold bounded decode26.63ms was slightly slower than first full decode24.91ms; repeated cached reads were~0.05ms versus~19ms full decodes. These are isolated decode/payload measurements, not whole-process memory gains. A real owned Wine client completed four package previews without archive downloads; warm-cache timing is not a before/after claim. See `tools/performance/baseline-preview-images.json`.

### F15 configurator availability resolved

`CanExecute` now queues one metadata-only inspection per command on a four-worker process limit. It does not execute configurator constructors or create/migrate settings. Native schema validation also runs off the caller. Completion posts the command notification to its owner context. Configure no longer forces a full UI-thread GC; the built-in modal configurator loader is disposed after close. Custom modeless windows retain their prior lifetime contract.

Native Windows: 9 focused tests, 65 startup and 81 loader regressions passed; WPF/test builds passed. A gated worker fixture left the caller available (0.0132 ms initial check), inspected only once, and posted notification through the owner context. This is a responsiveness/correctness check, not a whole-client speed claim. See `tools/performance/baseline-configurator-availability.json`.

### 1.8 cheap DPI and opaque-window relief validated

The launcher now embeds PerMonitorV2 awareness. `UseOpaqueWindows` is nullable: automatic enables opaque launcher windows under Wine; explicit true/false overrides it after restart. Theme chrome/resize bindings remain; custom configurator windows are untouched. The setting uses a separate settings row and English fallback resources. Theme switches preserve the startup-selected composition mode.

Native Windows7policy+9configurator+16image tests passed. Actual diagnostic launcher settings windows rendered at96/144/192DPI in WinBoat and the owned real-mod Wine instance, with correct1x/1.5x/2x pixel scaling and `AllowsTransparency=false`; explicit transparent mode also rendered on both. Captures were visually inspected. RenderTargetBitmap measures WPF content, not GPU/compositor performance; no frame-rate/startup gain is claimed. The existing settings action row still clips at700DIP minimum width. First Wine framework-dependent/self-contained layout mismatch failed before App; final matching self-contained runs passed without runtime installation. Owned prefix registry/config bytes restored. See `tools/performance/baseline-window-dpi.json`.

### 2.0c Phase1 deletion service and minimal list integration

Default removal now recycles on Windows; permanent removal is an explicit confirmed option. The non-UI plan includes nested installed mods, rejects root/outside/stale selections, and warns about enabled transitive dependents in every game. Only actually removed IDs are cleaned from every application enabled/sort list. Partial failures report affected paths and do not erase remaining folders. Native shell operations run on a separate STA with the correct x86/x64 header packing; cancellation stops the remaining batch. The per-game list has extended selection, Del, context entries and a detail button. Pending saves finish before removal. Input gating preserves the list after cancellation; disabling the page had cleared its filtered items during Wine testing.

Final supported checks:11 native deletion tests,4 portable Linux trash tests, standalone native x86 Unicode recycle/restore, and228 distinct native regression tests passed (4 Linux-only skips). All recycle test payloads were restored; bins were not emptied. WPF/test builds passed after initial compiler corrections.

Wine trash is deliberately unavailable: Z-drive shell recycling was unsupported, and a host-trash experiment failed with access denied. The owner asked to stop this effort in favor of the planned native Linux frontend; experimental path translation and its test mode were removed from shipping code. Wine cancellation, multi-selection and both-game warnings were exercised, but successful Wine trash is not claimed. Native Linux home-trash moves are implemented/tested; cross-device failures preserve the source. Application saves are not a multi-file transaction: a failing config is reported while other cleanup continues. See `tools/performance/baseline-mod-deletion.json`.

### 1.7#7 shared launcher R2R: compatibility experiment rejects a flag-only change

The release currently has two apphosts sharing one AnyCPU managed tree. Native Windows controls ran the same probe as x86 IL and x64 R2R successfully. Replacing the x86 process's main DLL with the x64 R2R image caused `BadImageFormatException` (exit-532462766), including with `COMPlus_ReadyToRun=0`. The private x86 runtime was self-contained; no system runtime changed. The probe demonstrates a compatibility failure, not a startup speed measurement. `Publish.ps1` remains unchanged. Per-architecture R2R belongs with the later packaging/frontend work, which must preserve portable/user paths, assets, native dependencies, protocol handlers and updates. See `tools/performance/baseline-launcher-r2r-compatibility.json`.

### 1.3 remaining export fallback: preserve identities until the ALC audit

Phase1 caches context-owned reflection results, looks up exported names directly, and retains the first context when every exported type already has its shared identity. The general identity-changing path still reloads: arbitrary `IExports.GetTypes/GetTypesEx` code can return app-dependent types, while a mod already bound to private API types cannot acquire the shared identities in place. The existing500-mod synthetic case still records201 export assembly loads. General single-load support therefore remains a follow-up to the explicitly later ALC/library audit; it must preserve isolation, shared API identity and unload behavior. Existing loader regressions pass, and no claim of eliminating all double loads is made.

### Final Phase1 validation pass

The final portable matrix completed225 samples across45 rows with the same SDK11.0.100/.NET10.0.14 as Phase0. At500mods, dependency resolution changed21.3447ms/45,527,696B→1.0103ms/224,512B; malformed discovery2038.124ms→24.3547ms; large-tree service initialization432.0737ms/113,918,632B→62.6441ms/21,571,680B. These are whole-campaign observations with filesystem/component caches not reset. Metadata refresh intentionally costs more for correct JSON equality:3.3486ms/796,176B→4.8511ms/1,364,288B. Unchanged refresh notifications stayed0. Per-item evidence supplies attribution and tradeoffs.

Native Windows validation covers228 distinct passing tests plus4 Linux-only skips, with an additional successful standalone x86 Unicode recycle/restore probe. IO suites against net5/net7 each passed91 with4 platform skips; the Linux trash helper passed4. A current-source diagnostic R2R loader initialized the owned22-mod P3R/Femc workload and reported readiness/completion in4.43s; this single smoke is not a before/after, main-menu, gameplay or frame-rate result. Existing third-party mod diagnostics were left unchanged. The original backup’s5879 file size/mtime records and49 config hashes match; owned test prefixes are idle. See `tools/performance/phase1-validation.json` and `tools/performance/baseline-phase1-final.json`.
