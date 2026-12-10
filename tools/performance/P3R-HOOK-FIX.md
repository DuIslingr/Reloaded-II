# P3R/Femc hook crash: library fix and runtime retest

**The demonstrated crash is fixed. Both .NET 10.0.16 and 11.0.1 now initialize the existing 22-mod P3R/Femc workload and survive the post-initialization observation.** The .NET 10 Femc menu was captured directly; the user confirmed the .NET 11 main menu. The subsequent [production .NET 11 migration](NET11-MIGRATION.md) integrates legacy-mod compatibility without requiring replacement mod DLLs.

This supersedes the game compatibility hold in the [initial runtime comparison](RUNTIME-COMPARISON.md). See the [checked results and evidence hashes](baseline-p3r-hook-fix.json).

## Cause and smallest fix

The hooks mod carries Hooks 4.3.2, Buffers 2.0.0 and Assembler `1.0.14-mem-buffers-2.0`. These differ from the newer local library clones. Inspection of the cloned library sources led to the assembler wrapper and its native FASMX64 image.

FASMX64 uses 32-bit absolute addresses internally. In the failing .NET 11 game process, Wine placed it at `0x7FFFFFB80000`. At module offset `0x3814`, the native instruction writes through RDI after a 32-bit immediate was loaded into EDI. Relocation truncated the intended address, producing a write to `0xFFB821E3` instead of the module's data. The observed access violation therefore originates inside FASM during reverse-wrapper creation for the loader's process-exit hook.

The wrapper allocated its low-address text/result buffers **before** loading that native image. Moving those two allocations after `LoadLibraryW` lets FASM acquire its required low-address mapping first. The fixed game traces consistently report `0x7BE50000` with a 143,360-byte image.

The source fix moves four lines in the constructor. Public APIs, target frameworks, dependency versions, native bytes, relocation flags and hook semantics stay the same. It was backported to the exact existing mod dependency version and separately applied to current Assembler 1.0.16 source:

| Library source | Commit / review branch | Deployment in this experiment |
| --- | --- | --- |
| Current upstream-version source | [4b6231d](https://github.com/DuIslingr/Reloaded.Assembler/commit/4b6231d), `codex/load-fasm-before-buffers` | Built and tested independently; merged to the user's library fork `master` |
| Existing mod dependency backport | [b16701c](https://github.com/DuIslingr/Reloaded.Assembler/commit/b16701c), `codex/backport-fasm-load-order-1.0.14` | Only this managed DLL replaced in the owned P3R test copy |

[fix-assembler-load-order.py](fix-assembler-load-order.py) reproduces the exact tested source edits for either version, preserving existing bytes/line endings and refusing unrecognized source. Both source versions build for all their existing netstandard2.0/net5/net6 targets. The original Hooks, Memory and Buffers clones were used for tracing and remain unchanged.

## Causal checks

1. The original libraries failed on .NET 10/11 while .NET 9 controls initialized successfully, as recorded in the initial assessment.
2. Removing `LARGE_ADDRESS_AWARE` from the native image did not fix the game.
3. Disabling native `DYNAMIC_BASE` made a diagnostic .NET 11 run initialize. That identified the address-placement dependency. **That binary change was discarded.**
4. A source-level load-order candidate passed with the exact original native DLL restored.
5. An **unchanged rebuild of the identical old assembler source**, using the same SDK, net6 target and dependency versions, still failed on .NET 11. The reordered rebuild passed. This distinguishes the fix from a compiler/rebuild effect.
6. The final fixed library passes the real game on .NET 10/11 and the .NET 9.0.23 backward-compatibility control.

The native image SHA256 remains `2e3ba7479e764206008e1dcd7754eca23e4f863ebef3f15d3e1df58bbee55497`. Its original ASLR/relocation declarations are preserved. FASM retains its low-address contract; this change corrects the demonstrated startup ordering rather than making its internals use arbitrary 64-bit addresses.

## Regression and game results

| Check | .NET 10.0.16 | .NET 11.0.1 |
| --- | --- | --- |
| Native Windows loader regression union | 230 passed; 4 Linux-only skips | 230 passed; 4 Linux-only skips |
| Existing mod's fixed assembler, native x64 | 7 passed | 7 passed |
| Existing mod's fixed assembler, native x86 | 7 passed | 7 passed |
| Current upstream-version fixed assembler, native x64 | 7 passed | 7 passed |
| Existing mod's fixed assembler, Wine x64 | 7 passed | 7 passed |
| Current upstream-version fixed assembler, Wine x64 | 7 passed | 7 passed |
| Actual P3R/Femc managed initialization | Passed in every final trial | Passed in every final trial |
| Separate post-initialization observation | 60 seconds; additional 120-second menu run | 60 seconds |
| Main-menu evidence | Owned-window capture below | User confirmation |

The seven library tests are the library's existing tests, linked without changing their bodies. They cover version lookup, known instruction bytes, 100-thread assembly activity, 5,000 assembler instances/disposal cycles, invalid input, assembling files and oversized text. Native Windows uses xUnit/VSTest. Wine uses a small synchronous driver that invokes those same methods and records each outcome/runtime; it does not reproduce xUnit scheduling. The concurrency test still creates its own threads.

Two packaging failures are preserved and excluded from the passing matrix: the first x86 bundle contained an x64 library and was rebuilt explicitly with `Platform=x86;PlatformTarget=x86`; the first current-source test bundle omitted native assets normally copied by its NuGet target. Corrected bundles passed all seven cases. The 230-test loader rerun uses the same immutable test binaries from the initial comparison; the library/game tests above directly exercise the fix.

![Femc main menu on the fixed .NET 10 test instance](screenshots/p3r-net10-fasm-fix-menu.png)

## Matched real-game startup measurements

After the stability checks and other tests finished, the same fixed managed assembler and original native DLL were used for one warmup per runtime and five balanced, fresh measured game processes per runtime. All twelve processes completed initialization, selected the intended runtime and retained a native FASM mapping below 4 GB. No forced GC or cache flush was introduced.

| Managed Initialize metric | .NET 10 | .NET 11 |
| --- | ---: | ---: |
| Median duration | 4,169.9 ms | 4,060.4 ms |
| Observed duration range | 3,981.6–4,297.8 ms | 3,878.8–4,359.9 ms |
| Median process-wide allocated bytes during the span | 147.55 MB | 151.52 MB |
| Median Gen0 / Gen1 / Gen2 collections | 7 / 7 / 5 | 7 / 7 / 5 |

.NET 11's observed median is 2.6% lower, with 2.7% more allocated bytes. The ranges overlap; five samples on one machine do not establish a decisive game startup advantage. These clocks start at managed `Initialize`, after bootstrapper/CoreCLR startup. Allocation and GC counters include concurrent process/mod work. The native module inventory is collected after the timed span. These are loader measurements, not FPS or a gameplay benchmark.

The earlier real-catalog/client measurements remain applicable as that code was not changed: .NET 11's complete real-mod preview pass had an 8.3% lower median under Wine, while the Windows redirected-drive preview timings were roughly tied. See the initial comparison for methods, ranges and limits; those client runs were not repeated to claim a new library-related gain.

## Runtime recommendation and remaining boundary

**Use .NET 11 as the next migration candidate for this fork**, carrying this library fix. It now passes the previously failing real-game gate and has modest observed Wine benefits. The game timing difference alone is too small to justify the choice. .NET 10 remains a working alternative.

Keep the packaging and hardware decisions explicit: this host validates modern Ryzen hardware, not older CPUs outside .NET 11's minimum instruction baseline. Both runtimes have the same currently documented support end date in the initial assessment. Native Windows P3R gameplay still was not tested because WinBoat has a display-only VirtIO adapter; native library and loader tests do not substitute for that game test. Full gameplay and frame-rate behavior remain unmeasured.

No production framework migration, installer, release package or upstream PR was created by this task. The user's assembler fork contains the small fix and separate backport branch for review. The owned P3R copy retains the fixed managed backport, with original files saved under ignored `artifacts/performance/runtime-hook-fix/original-fasm`. Original Steam game files and the user's backed-up Reloaded installation were not modified.

## Reproducing the result

- Clone the appropriate library version and run `python tools/performance/fix-assembler-load-order.py --repo <library-clone>`. Its source hashes match the two library commits above. Build the old-version game backport with its existing net6 target; do not substitute the current version's newer Buffers/Memory dependencies into the old mod as part of this fix.
- For x86 tests, build explicitly with both `-p:Platform=x86 -p:PlatformTarget=x86` and check the resulting PE architecture before bundling. Supply FASM native assets just as the package's build target does.
- [RuntimeInteropProbe](RuntimeInteropProbe/Program.cs) accepts `library-tests <test-DLL> <new-jsonl>` for the unchanged synchronous library methods under Wine. [run-windows-unit.ps1](run-windows-unit.ps1) accepts a validated `assembly` filename in its options for normal native xUnit runs.
- [profile-p3r.py](profile-p3r.py) accepts `--observe-after-init-seconds 0..120` and tracks the owned game even after Unreal renames its main thread. It restores the loader setting and stops only its own capped scope.
- [profile-fixed-p3r.py](profile-fixed-p3r.py) validates the original native image hash and the staged fixed managed DLL before alternating `hookfix-loader10/11` with their private runtimes. It rejects an unexpected runtime or out-of-range native mapping.
- [summarize-p3r-hook-fix.py](summarize-p3r-hook-fix.py) validates native test counts, Wine outcomes, stability captures, source control failure, matched timing counts and cleanup before writing the checked baseline.

All builds and game scopes use the required 8 GiB memory / 2 GiB swap limits. Test prefixes are idle and the game's loader setting was restored. The original backup still matches all 5,879 size/mtime records and 49 config hashes. Raw test results, source clones, native-address traces and rejected diagnostic attempts remain under ignored `artifacts/performance/runtime-hook-fix` and the existing owned P3R artifact root.
