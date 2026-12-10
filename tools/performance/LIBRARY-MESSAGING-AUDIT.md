# Messaging-library audit fixes

Completed 2026-12-10 as the next unfinished library-audit item in the execution plan. This is a focused receive-path and server-listener change, not completion of the Hooks/Buffers/ALC audits or the updater redesign.

The library changes are committed to [DuIslingr/Reloaded.Messaging](https://github.com/DuIslingr/Reloaded.Messaging), ending at [`2453795`](https://github.com/DuIslingr/Reloaded.Messaging/commit/2453795). The application-side password policy is a separate Reloaded-II commit. [Checked results](baseline-library-messaging.json) preserve counts and raw-evidence hashes.

## Scope and invariants

The receive path is `LiteNetLibHost.OnNetworkReceive` → dispatcher → header reader → typed handler → optional decompression → serializer. A connected peer controls the frame bytes and declared decompressed size. Custom serializers, compressors and callbacks are trusted application code. The application normally binds to loopback; external binding is an explicit option.

The changes enforce three invariants:

1. Header fields are read only after the required bytes exist, and public byte-indexed lookups stay inside their table.
2. A declared decompression size is validated before renting memory; built-in decompressors cannot pass an incompletely written pooled buffer to the serializer.
3. Enabling external listening requires a nonblank password. Invalid reconfiguration stops the listener and reports the problem without throwing out of the configuration callback.

## Corrections to the source-reading plan

The plan's direct wire-type-255 claim was too broad. The high bit denotes compression, and `ReadHeader` strips it before dispatch: decoded wire IDs are **0–127**. The 255-slot allocation is still wrong for the public `GetHandlerForType(byte)`/`RemoveHandler(byte)` range, but a wire byte of 255 does not directly index slot 255. The corrected table covers all 256 public byte values. No remote exploitability claim follows from that API fix.

The unsafe header reads did lack length checks. The compressed-size field also reached `ArrayPool.Rent` without a library-level budget. Those paths now fail with managed validation errors before reading missing fields or requesting an out-of-budget buffer.

## Focused changes and compatibility

| Review unit | Change |
|---|---|
| [`b1963f9`](https://github.com/DuIslingr/Reloaded.Messaging/commit/b1963f9) | Complete public dispatch table; validate ordinary/compressed header lengths and negative size declarations; preserve little-endian framing and all valid wire IDs. |
| [`ac46ecc`](https://github.com/DuIslingr/Reloaded.Messaging/commit/ac46ecc) | Configurable per-message decompression limit; validate built-in decompressor completion and output length. |
| [`72723ce`](https://github.com/DuIslingr/Reloaded.Messaging/commit/72723ce) | Wait for the test fixture's loopback connection before sending; bound both fixture waits. |
| [`2453795`](https://github.com/DuIslingr/Reloaded.Messaging/commit/2453795) | Check fixed-width raw serializer input length before copying; retain existing prefix-read behavior for larger spans. |

Existing reader/handler constructors remain available. Their default decompression limit is **64 MiB per compressed message**; new constructor overloads accept an application-specific positive budget. Legitimate larger payload users need an explicit higher limit. This is not a global memory/concurrency quota, and uncompressed messages keep their previous policy.

`ICompressor` keeps its method signatures. Its documented contract now requires a complete output span or an exception. The pass-through and Zstandard wrappers check output size; Brotli checks completion, consumed input and written output. Third-party compressors/serializers remain responsible for their own validation. The transport/application still owns handling of rejected frames; no blanket callback-exception suppression was added.

The application guard allows the existing empty-password loopback default and disabled server configurations. External blank/null/whitespace passwords leave the server stopped. Hot reload first stops the old listener, validates the new settings, and logs a clear error if rejected. No mod configuration schema or mod-facing interface change was introduced, and no test binds a live external listener.

## Validation

All local builds/tests used `systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G`.

- Baseline library tests: 11 passed; the existing loopback fixture timed out. It sent before the asynchronous connection completed. The production message changes and fixture correction are separate commits.
- Final compiled test targets: netcoreapp3.1 **29 passed**, net5.0 **29 passed**, net6.0 **30 passed**. These ran on the installed .NET 11 runtime via `DOTNET_ROLL_FORWARD=LatestMajor`; they do not establish execution on actual retired runtimes.
- All existing target frameworks of the five changed library components built without errors; no framework targets or package versions were added.
- Native WinBoat Windows 11, private .NET 11.0.1: **30 library tests**, **five application password-policy cases**, and **81 loader/IO/readiness regressions** passed. Temporary profile/cache ownership checks passed.
- The full application Windows CI passed **339 tests with four Linux-only skips**; the portable macrobenchmark matrix completed **225 samples**. Both are recorded in the results JSON. These are correctness changes with no performance-speedup claim. The macrobenchmarks do not exercise the patched library package.

WinBoat was stopped when native checks began. It was restarted for testing. Its published RDP port had changed from 47300 to 47301, exposing a stale constant in the test wrapper. The wrapper now discovers the active local Docker binding and continues sending credentials through stdin, rather than command-line arguments or stored argument files. Earlier failed connection attempts remain in the raw evidence. The VM was returned to its original stopped state after native validation.

## Deployment boundary and remaining work

**The patched messaging library is in the user's fork, not a published NuGet release. Reloaded-II's existing messaging package references are unchanged.** Merging the application listener policy therefore does not claim the application already ships all of the receive-path library fixes. A released, reviewed package and a separately validated dependency update are needed for that rollout. No NuGet release or upstream PR was published by this task.

Upstream open work was checked before editing. Messaging's open dependency update [PR #9](https://github.com/Reloaded-Project/Reloaded.Messaging/pull/9) is distinct; no duplicate was created. Dependency advisories, arbitrary third-party codec safety, transport-wide quotas, stronger remote authentication, Hooks buffer races, the Buffers locator race and the general ALC redesign are not resolved by this item.

The next unfinished library work is the Hooks audit, including the existing concurrency report and [absolute-jump PR #32](https://github.com/Reloaded-Project/Reloaded.Hooks/pull/32), then Buffers. Output-folder cleanup remains deferred until after the UI rewrite.

## Reproduction

With the library checkout on the recorded commits, run each existing test target under the capped scope with `DOTNET_ROLL_FORWARD=LatestMajor` when using the current runtime. Build the changed library projects without overriding their target-framework lists. The native tests use the existing `winboat.py`/`run-windows-unit.ps1` wrapper, private runtime bundle, and VSTest; the legacy test host receives a process-only major-roll-forward setting.

Raw TRX, build logs, native bundle manifests and the portable benchmark result are retained under ignored `artifacts/performance/library-messaging`. The results index includes the exact filenames and SHA256 hashes. Original mod installations and game files were not modified by this item.
