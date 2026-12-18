# .NET 11 migration: changes, compatibility and validation

The Windows application hosts now target .NET 11. The launcher and injected loader require **11.0.1 or a compatible later patch/minor**. The mod-facing interfaces keep their existing `netcoreapp3.1` contract. Shared published libraries reuse their established compatible assets; this migration adds no `net11` variants to those packages.

Checked results and evidence hashes are in [baseline-net11-migration.json](baseline-net11-migration.json). The [earlier runtime comparison](RUNTIME-COMPARISON.md) and [assembler investigation](P3R-HOOK-FIX.md) describe the experiments that preceded this production change.

## Framework and package changes

- Retarget the launcher, loader, internal launcher library, installer modern targets, tools, test hosts, performance helpers and new-mod template to .NET 11.
- Pin the SDK baseline to `11.0.100`, allowing later stable feature-band/patch updates. Windows CI was also tested with SDK `11.0.101`.
- Keep the .NET Framework 4.7.2 installer bootstrap target so installation does not depend on an already installed .NET 11 runtime. Its target spelling is now canonical lowercase `net472`.
- Use stable McMaster.NETCore.Plugins `2.0.0` in the launcher library and MetadataLoadContext `11.0.0`. The previous plugin beta reference did not identify a published exact version.
- Use ILLink `11.0.0`, which runs on the SDK baseline's bundled runtime. Application runtime requirements remain 11.0.1. Remove two unreferenced backup project files.

No C# runtime-async opt-in, GC policy change, native assembler flag change or new launcher R2R policy was introduced.

## Why shared libraries do not need more framework builds

A .NET 11 application can consume compatible older library assets and still use the .NET 11 runtime/JIT. The final shared-library targets are:

| Library | Package assets retained |
|---|---|
| IO, Update, Update.Packaging | `net5.0;net7.0` |
| Server | `net5.0;net9.0` |
| Community | `net5.0` |
| Mod.Interfaces | existing `netcoreapp3.1` |
| Installer.DependencyInstaller | existing `netstandard2.0` |

The initially added `net11` variants were removed after checking the user's packaging concern. Framework targets are compile-time package assets, not separate bundled runtimes. The application release contains no old target directories or bundled CoreCLR runtime. NuGet selects an applicable library asset; the launcher also needs the normal .NET 11 Desktop runtime.

One portable target is possible where the API/dependency surface permits it. IO needs special care: [`IConfig<T>`](../../source/Reloaded.Mod.Loader.IO/Config/IConfig.cs) has an instance `GetJsonTypeInfoNet5` contract for .NET 5 and a static-abstract `GetJsonTypeInfo` contract for .NET 7+. Replacing these with one .NET Standard assembly is an API compatibility project, rather than a target-name edit. A shared implementation plus small compatibility facades is another option. This migration preserves those established contracts.

The remaining copies in the application package serve a different purpose: shared AnyCPU launcher IL, an x86 apphost, and separately compiled x86/x64 loader R2R trees. Consolidating the visible launcher/helper packaging remains deferred. Output-folder cleanup and DLL organization are explicitly scheduled **after the UI rewrite**, at the user's request; no output layout change is part of this migration.

## Legacy hooks compatibility

Existing hooks mod releases still contain the assembler wrapper that allocates constrained buffers before loading FASM. The [canonical assembler fix](https://github.com/DuIslingr/Reloaded.Assembler/commit/4b6231d) changes that order in the library, but no updated NuGet/mod release was assumed here.

The loader therefore preloads the selected hooks mod's existing `FASMX64.DLL`/`FASM.DLL` before its managed entry point runs. It preserves the wrapper's working-directory-first lookup and architecture-specific mod path. Absence is allowed for future backends. The native reference stays alive for the process lifetime because generated hooks/delegates can outlive an individual mod context.

The game checks used the **original managed assembler and original native FASM bytes**. FASM mapped at `0x7BE50000`, below its 32-bit absolute-address limit. No mod rebuild, native patch, ASLR change or library-replacement step is required from users of this loader.

## Publish failures found and corrected

1. **ILLink root names:** the older custom targets passed an intermediate file path to `RootAssemblyNames`; ILLink 11 rejected it with IL1032. The loader, server-mod and template targets now pass the assembly filename without its extension. Failure and corrected publishing were checked in an isolated copy; loader x64/x86 R2R and template trimming were also exercised.
2. **Installer target casing:** `TargetFrameworks=NET472;...` restored an asset key that did not match `publish -f net472` under the new SDK. Using `net472` consistently restores and publishes the bootstrap installer correctly.
3. **False-green publishing:** PowerShell previously continued after a failed external build command. The first CI run passed despite omitting `Setup.exe`. `Publish.ps1` now checks every native build command's exit code and throws on failure. Subsequent artifacts were inspected for both the GUI bootstrap installer and the native CLI installer; CI status alone was not used as packaging evidence.

## Validation boundaries

All local builds/tests used scopes capped at 8 GiB RAM and 2 GiB swap. Native Windows testing used WinBoat's Windows 11 VM and private .NET 11.0.1 runtimes. No global runtime installation, UAC invocation or machine runtime update was performed.

- The full Windows CI loader/launcher suite, separate native IO and installer suites, and x86 loader checks are recorded with exact counts in the results JSON. These suites overlap; their counts must not be summed as distinct coverage.
- Linux IO tests run on the .NET 11 host while explicitly loading the retained net5/net7 IO builds. This checks those assets on the migrated host, not execution on actual .NET 5/7 runtimes.
- The dependency checker selected the correct x64/x86 Desktop 11.0.1 installers and deduplicated Core downloads. Direct Core/Desktop URL checks returned HTTP 200 for all four architecture/framework combinations. Controlled worker tests cover installer sequencing, cancellation, exit codes and cleanup without installing anything.
- Windows NativeAOT CLI publishing and its native PE structure were checked. A real system installation was not performed. The .NET Framework bootstrap executable is also present in the corrected release artifacts.
- P3R/Femc is a Proton game check, not native Windows gameplay testing. The WinBoat VM has no suitable gaming GPU. The user confirmed the Femc main menu; a uniquely named capture was checked against the owned executable's PID/window ID. Reusing a screenshot path had left an earlier prompt visible in the client's preview; the new filename resolved that display mismatch.
- One preliminary launch completed loader initialization and then faulted inside `P3R.exe+0x1739D6E` while reading `0xFFFFFFFFFFFFFFFF`. Its cause is unassigned; it is not the demonstrated FASM write fault. The record retains this failure alongside successful observations. Unrelated game/mod fixes were not attempted.

## Final measured results

| Check | Result |
|---|---|
| Full native Windows CI suite | 334 passed, four Linux-only skips |
| Native Windows x86 loader suite | 81 passed |
| Native Windows IO suite | 99 passed |
| Native Windows and Linux installer suites | 44 passed on each |
| Linux IO, each retained target | 91 passed, four Windows-specific skips |
| Index-builder tests | Four passed |
| Final P3R/Femc observation | Main menu captured; alive through the 120-second post-initialization window |

Selected 500-mod macro medians, pre-migration → final .NET 11:

| Workload | Before | After |
|---|---:|---:|
| Dependencies | 1.030 ms | 0.925 ms |
| Malformed-input discovery | 26.995 ms | 15.325 ms |
| Large-file services | 66.955 ms | 63.591 ms |
| Metadata refresh | 5.013 ms | 4.470 ms |

These are measured fork/workload results, not universal runtime gains. Large-file service allocations fell from 21,571,680 to 19,635,248 bytes. Other selected rows have overlapping timing ranges; the JSON retains them rather than treating every median change as conclusive.

The matched Wine comparison is effectively unchanged: page/path presence 788.4 → 798.8 ms (ranges 761.3–801.3 and 783.6–825.4); real previews 332.8 → 333.3 ms (ranges 315.2–352.8 and 312.8–350.1). All 47 preview sets, 5,582 files and 315 ignored files match. The layout runs recorded zero HTTP events. This does not establish a Wine startup-speed improvement from retargeting the launcher library.

[Verified final-build Femc menu](screenshots/p3r-net11-final-menu-f26acfea8841.png).

## Performance method

Portable macrobenchmarks compare a fresh source snapshot of pre-migration commit `a3d5fa4e` on the installed .NET 10.0.14 runtime with the final .NET 11.0.1 candidate. Both use SDK 11.0.100 and the retained compatible IO target. There are 45 cases and five fresh-process samples per case, with result counts and unchanged-refresh notifications checked. Measurements include first-call JIT/type initialization; generated fixtures warm file caches. The runs are sequential before/after, so environmental drift remains a limitation.

The Wine comparison uses .NET 11.0.1 on both sides: the earlier host-only candidate versus the final migration, including the launcher library and dependency updates. It uses the same owned 53-config client catalog and 47-config real preview fixture, one warmup per candidate and five balanced measured runs per candidate. No new mods are downloaded. Preview file counts, ignored counts and ignored-set hashes must match in every run.

The diagnostic client omits runtime installation, self-update checks and bootstrapper sanity writes. `startup-base-page-rendered` is a historical event name measuring page/path presence, not verified first paint. No FPS or general game-performance claim follows from these checks. Exact medians, ranges, allocations, HTTP event counts and raw hashes are in the results JSON.

## Reproducing focused checks

Build with SDK 11 inside the repository's capped scope. Set `RELOADEDIIMODS` to an owned artifact directory when building the loader tests; the server mod otherwise derives an unsuitable root output path when that property is empty.

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G \
  dotnet build source/Reloaded.Mod.Loader.Tests/Reloaded.Mod.Loader.Tests.csproj \
  -c Release -p:EnableWindowsTargeting=true -p:Platform=AnyCPU \
  -p:PlatformTarget=x64 -p:GeneratePackageOnBuild=false \
  -p:RELOADEDIIMODS="$PWD/artifacts/performance/net11-migration/test-mods"
```

`prepare-net11-validation.py` bundles current loader, IO or installer tests with a private 11.0.1 runtime and the already prepared Windows VSTest/VC tools. It validates the five loader fixtures and handles their architecture-specific output paths. Use an unused destination, then run its copied PowerShell script through `winboat.py`. Use `Platform=x86;PlatformTarget=x86` for an x86 test build; `PlatformTarget` alone can reuse incompatible project-reference outputs.

`run.py --dotnet <private-host>` supports the portable before/after runs. `profile-net11-migration.py --comparison <owned-comparison> --preview-installation <owned-installation> --output <result.json> --after-directory <owned-candidates> --name <unused-prefix>` reproduces the matched Wine layout/local-preview checks. Raw artifacts and isolated copies are under ignored `artifacts/performance/net11-migration`; results link back to their hashes.

The original backup's 5,879 file size/mtime records and 49 configuration hashes were checked unchanged. Test runners restore the owned profile's loader path and stop only their own scopes. The previously fixed managed assembler is restored to the owned baseline copy after the original-mod compatibility checks.
