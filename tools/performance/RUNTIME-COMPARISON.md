# .NET 10 versus .NET 11: Windows, Wine and P3R/Femc

**Follow-up:** the real-game compatibility blocker described below was subsequently resolved by the [assembler load-order fix and runtime retest](P3R-HOOK-FIX.md). The [production .NET 11 migration](NET11-MIGRATION.md) is now validated. The original results below remain unchanged as historical evidence.

**Hold the production migration.** .NET 11 has the more promising measured Wine results on this machine, but both candidates fail the required real P3R/Femc startup check. Neither is a validated replacement for the current game loader. No production framework, dependency or runtime installation was changed.

The [machine-readable results](baseline-runtime-comparison.json) contain medians, ranges, runtime download provenance, candidate manifests and raw-evidence hashes. Raw logs, TRX files, screenshots and isolated source copies remain under ignored `artifacts/performance/runtime-comparison`; real-game captures remain in the existing owned P3R artifact directory.

## Controlled candidates

- Production source: `0e287aaa0a8f487ce146190982ae6d2746356c56`; both candidates compiled with SDK `11.0.100`.
- Private Windows Core and Desktop runtimes: **10.0.16** and **11.0.1**, verified against SHA512 hashes in Microsoft's release metadata. No installers, global environment changes or machine runtime updates.
- Retargeted hosts: launcher, loader, Windows test/performance/UI probe projects. Shared libraries and mod-facing interfaces retain their original target frameworks and package versions. This measures a host retarget plus matching runtime, rather than merely rolling one binary forward.
- Existing third-party mod binaries were not rebuilt or updated. The test project's own net7 fixture mods were rebuilt from unchanged sources; those unit tests do not establish compatibility of every third-party mod.
- Own-code Runtime Async was **not** enabled. .NET 11's runtime libraries can still differ internally. Both launcher candidates use separate win-x64 self-contained R2R output; both shipping loader candidates use framework-dependent win-x64 R2R with the existing RobustILLink policy. The shared x86/x64 release packaging was not changed.
- Builds and host test scopes use `MemoryMax=8G`, `MemorySwapMax=2G`. WinBoat itself has two virtual CPUs and 4 GiB RAM. Its graphics devices are VirtIO DOD and the RDP display adapter; no gaming GPU is assigned.

The real preview fixture has **47 configs, 46 unique mod IDs and 5,582 payload files**. The separate Wine launcher clone has **53 configs**, including the six small mods installed during the earlier authorized download assessment. Both runtimes use that same clone. The actual P3R/Femc test retains the existing 22-mod dependency closure, Femc 2.7 and the previously tested PR448 content.

## Compatibility results

| Check | .NET 10.0.16 | .NET 11.0.1 |
| --- | --- | --- |
| Native Windows regression union | 230 passed; 4 Linux-only skips | 230 passed; 4 Linux-only skips |
| Native Windows settings render with the 47-mod fixture | Passed, 96 DPI | Passed, 96 DPI |
| Wine settings render with the 53-config client clone | Passed, 96 DPI | Passed, 96 DPI |
| Existing 47-mod publish previews | Exact results on Windows and Wine | Exact results on Windows and Wine |
| Unchanged hooks-mod assembler, native Windows x64/x86 | Passed | Passed |
| Loader process-exit hook in a disposable native Windows x64 child | Passed | Passed |
| Same assembler/hook probes under Wine x64, including thread-pool hook setup | Passed | Passed |
| Actual P3R/Femc loader startup under Proton | **Fatal early exit** | **Fatal early exit** |
| Native Windows P3R/Femc gameplay | Not run: VM lacks a gaming GPU | Not run: VM lacks a gaming GPU |

The regression union covers loader loading/exports/lifecycle, IO/config, local updater, startup/dispatcher behavior, request cancellation/coalescing, Steam lookup, configurator inspection, images, rendering and deletion. It includes two pre-existing image measurement cases. The four skipped cases are explicitly Linux-only trash tests. This is a selected offline regression matrix, not every repository test or a test of every game's mod behavior.

The exact preview result sets match for all 47 configs across every measured process and both operating systems: IDs, file counts, ignored counts and normalized ignored-set hashes. Catalog and preview checks inspect real mod data; they do not execute every mod or open every mod's configuration dialog. Native UI checks capture the settings page, with injection disabled in the owned app fixture. They are not a native game test, and the fixture's stale game executable paths do not provide a usable native game installation.

### Real-game failure and controls

The .NET 9.0.10 control and a separate private **9.0.23** control both complete loader initialization with the existing mod closure. The latter diagnostic capture reports about 4.39 seconds inside managed initialization; it is a single control, not a performance comparison.

Both new runtimes terminate before initialization completes. Wine's event log confirms the intended runtime versions and an unhandled `c0000005` at this path:

```text
Reloaded.Assembler.Assembler.Assemble
Reloaded.Hooks.Tools.Utilities.AssembleRelativeJump / CreateJump
Reloaded.Hooks.X64.ReverseWrapper.Create
Reloaded.Hooks.ReloadedHooks.CreateHook
Reloaded.Mod.Loader.Utilities.ProcessExitHook
Reloaded.Mod.Loader.EntryPoint.SetupHooks
```

The .NET 10 **untrimmed, IL-only** loader fails at the same path. Disabling trimming and R2R therefore does not resolve that candidate's failure. A second .NET 11 game run confirms the same failure location. Existing UE4SS diagnostics were not changed or treated as the issue to fix.

The unchanged assembler can assemble `RET` correctly on all three runtimes. Creating the actual loader's process-exit hook also succeeds outside the game, both on the entry thread and on a thread-pool worker under Wine. These controls narrow the failure to something the full game/loader context introduces; they **do not identify its root cause**. No calling-convention rewrite, hook bypass, mod patch or runtime workaround was promoted on that evidence.

There is no valid new-runtime loader-initialization timing, main-menu, gameplay or FPS comparison. The game failure is a compatibility result, not a speed measurement.

## Measured performance

Numbers below are observed medians. They are within-platform comparisons; the Windows and Wine storage paths are different.

| Workload / metric | .NET 10 | .NET 11 | Change in observed median |
| --- | ---: | ---: | ---: |
| Wine App construction → BasePage presence | 801.6 ms | 784.0 ms | 2.2% lower |
| Wine client CPU at that point | 830 ms | 760 ms | 8.4% lower |
| Wine client allocated bytes at that point | 32.20 MB | 31.92 MB | 0.9% lower |
| Wine complete 47-mod preview pass | 340.0 ms | 311.8 ms | 8.3% lower |
| Wine preview-helper time, summed over mods | 170.8 ms | 163.4 ms | 4.3% lower |
| Wine preview CPU | 250 ms | 230 ms | 8.0% lower |
| Windows complete 47-mod preview pass over redirected drive | 8,501.3 ms | 8,544.6 ms | 0.5% higher |
| Windows preview-helper time over redirected drive | 2,902.0 ms | 2,965.9 ms | 2.2% higher |
| Windows preview CPU | 2,367.2 ms | 2,234.4 ms | 5.6% lower |

Wine has five measured fresh processes per runtime after a separate warmup for each, in balanced order. The filesystem is warm; no cache flush or forced GC. Wine client readiness ranges overlap: 791.5–824.3 ms on 10 versus 749.6–802.7 ms on 11. Complete preview ranges are 314.7–351.0 ms versus 303.7–315.7 ms. These are small samples on one machine, not confidence intervals or a universal speedup claim.

The historical trace stage is named `startup-base-page-rendered`, but the automation actually detects **BasePage presence in the visual tree**. Its clock starts during App construction, after native process/CoreCLR startup. It does not establish first paint or completion of the page animation. Separate layout captures verify rendering. Fixed screenshot delays and full Proton process lifetime are excluded from the readiness claim. Diagnostic startup omits prerequisite installation, unrelated update checks and bootstrapper sanity writes identically in both candidates.

Windows has four measured processes per runtime after excluding the first pair as warmups. It reads the owned data over FreeRDP's redirected drive. Complete-pass ranges overlap: 8,389.2–8,592.7 ms versus 8,398.1–8,580.8 ms. This IO-heavy result is not representative of a local Windows SSD, and its absolute duration must not be compared to Wine's local filesystem result.

Windows preview allocations decrease from 10.84 to 10.72 MB, while working set increases from 53.48 to 55.88 MB. Wine client working set at BasePage presence is essentially unchanged: 361.87 versus 361.36 MB. Different resource counters/platforms should not be compared as interchangeable process-memory measurements.

No HTTP events were observed in the ten measured Wine layout runs. Previews are local; no new mod downloads or GameBanana load test was performed for this comparison.

## Decision and next gate

Do **not** choose .NET 10 as a compatibility fallback on these results: it fails the same required real-game gate as .NET 11. Do **not** ship .NET 11 because of the modest Wine medians either. Keep the production runtime unchanged while reducing the full-context assembler/hook failure to a reproducible library/hosting case, then rerun the actual 22-mod game workload before selecting a target.

.NET 11 remains the more interesting next candidate to validate. A direct migration would avoid doing two host migrations, but the measured benefits are modest and conditional. Both versions currently have the same support end date, **November 14, 2028**, according to [Microsoft's support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). The current .NET 9 runtime is out of support, so retaining it here is a temporary compatibility hold, not a long-term recommendation.

Selection must also account for .NET 11's raised x86/x64 instruction baseline and newer R2R target. Passing on this Ryzen host does not validate older hardware. The [official runtime notes](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime) distinguish the x86-64-v2 minimum from the x86-64-v3 R2R target; the latter can cause additional JIT work on supported v2 CPUs. It is not a blanket AVX2 minimum.

After the game gate passes, validate the later per-architecture packaging/update work, remaining ALC identity/unload boundaries and the agreed hardware support floor. This experiment does not remove those plan items.

## Reproduction and artifact hygiene

1. Use [prepare-runtime-comparison.py](prepare-runtime-comparison.py) for private runtime/source candidates. Pass `--action runtime --architecture x64|x86` and `--version 10.0.16|11.0.1`; use a new destination each time. `--action source --loader-profile` adds only Initialize entry/readiness/completion instrumentation; `--client-profile` reuses the existing bounded client diagnostics.
2. Build isolated copies with the commands in the existing performance tooling, keeping SDK/configuration/architecture/dependencies fixed. Loader publish uses `-r win-x64 --self-contained false -p:Platform=AnyCPU -p:PlatformTarget=x64 -p:PublishReadyToRun=true`. Launcher and preview runners are self-contained with the exact `RuntimeFrameworkVersion`.
3. Native tests use [run-windows-unit.ps1](run-windows-unit.ps1) with `framework: "10.0"` or `"11.0"` in the options. Existing guarded native layout/real-preview runners supply UI and real-data checks. The UI shim points app/mod directories at its owned clone and disables injection; other profile directories remain scratch-owned.
4. Build [RuntimeInteropProbe](RuntimeInteropProbe/RuntimeInteropProbe.csproj) with `-f net9.0|net10.0|net11.0` and matching RID. Its third argument optionally tests the supplied loader's process-exit hook in that disposable child; fourth argument `threadpool` matches the production dispatch context. The assembled RET is never executed. [prepare-runtime-interop.py](prepare-runtime-interop.py) bundles the unchanged hooks mod and prepared private runtimes for [the native runner](run-runtime-interop.ps1).
5. [compare-runtime-wine.py](compare-runtime-wine.py) alternates prepared clients and real preview runners in a separately owned/rebased client clone. Use `--comparison`, `--preview-installation` and an unused `--name`. Stop builds and other tests before timing. The first two processes are warmups.
6. [profile-p3r.py](profile-p3r.py) accepts `--dotnet-root` only inside the owned game root. It sets the runtime for that process and restores the loader setting in `finally`. Each trial must have a fresh name; it stops only its own memory-capped scope.
7. Generate the checked summary with `python tools/performance/summarize-runtime-comparison.py --root artifacts/performance/runtime-comparison --game-root <owned-P3R-root> --output tools/performance/baseline-runtime-comparison.json`.

The original backup retained all **5,879** size/mtime records and **49** config hashes. The new client clone and owned game prefixes were idle after testing; the game's loader setting was restored. Native runners removed their owned profiles, caches and scratch directories. No upstream PR or maintainer message was sent.

Preserved failed setup attempts are excluded from results: an initial runtime download selector selected apphost packs and no tests ran; an initial probe omitted optional constructor arguments; Wine console stdout required explicit JSON output; one RDP connection disconnected before completing its extra regression group and was retried successfully. Incorrectly labeled downloads are excluded by the runtime architecture manifests. None of these setup failures was counted as a runtime compatibility failure.
