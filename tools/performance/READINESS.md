# Loader readiness contract

Phase 1.1 keeps a newly created application's primary thread suspended until
the loader reports success or explicitly requests the existing delayed startup
path. `LoaderSetupTimeout` is now a still-loading notice threshold, not a deadline
that resumes an unfinished application. The WPF dialog runs initialization on a
worker, shows elapsed time, and remains cancellable.

For a process created by `ApplicationLauncher`, cancellation or failure terminates
that process. It never falls back to resuming after an exception. Cancellation
and the commit to resume are ordered atomically; a cancellation arriving after
the successful commit does not kill a successfully launched game. Native process
and thread handles use owning safe handles. Termination is asynchronous: cleanup
waits for an already terminating process instead of treating a second
`TerminateProcess` access-denied response as a new launch failure.

For injection into an already running process, cancellation stops the readiness
wait; it does not kill the application or unload injected code. The native
injection call itself remains synchronous. Automatic injection has no progress
window; its existing caller still observes process exit or reported failure.

## Compatible shared status

The mapping name and 4096-byte allocation are unchanged. The native bootstrapper
only checks that the mapping exists and needs no new binary or ABI change.

| Offset | Field | Meaning |
|---:|---|---|
| 0 | `Port` | Existing legacy port field |
| 4 | `IsInitialized` | Existing flag; true for ready or explicitly deferred |
| 8 | `ProtocolVersion` | 0 legacy; 1 extended protocol |
| 12 | `Status` | 0 loading; 1 ready; 2 deferred; 3 failed |
| 16 | Failure text length | UTF-16 character count, bounded to 512 |
| 32 | Failure text | Bounded UTF-16 payload, written before failed status |

New readers accept the legacy ready bit when version is zero. For version one,
they use the explicit status even if the legacy flag disagrees. Unknown versions
or statuses are errors, not readiness. Failed initialization no longer sets ready
after its error dialog returns. The payload is available before the launcher's
failure cleanup stops its owned child.

The existing delayed loading path needs the application to run before loading
mods. It publishes `Deferred`, then updates to ready or failed after its callback.
Setup and deferred completion are serialized, with a recheck after publishing so
reentrant callbacks cannot leave an older outcome in the mapping. No delayed
injection hooks or game protection logic were added or changed.

`Exists` closes its native probe immediately. `TryOpenExisting` does not create
a mapping and does not throw for ordinary absence. It holds a temporary native
reference while opening the managed reader, then retains one mapping/view pair
for polling. Readers and views are explicitly disposed. The temporary native
lease prevents the mapping disappearing between the probe and managed open.
See Microsoft's [file-mapping lifetime documentation](https://learn.microsoft.com/en-us/windows/win32/memory/closing-a-file-mapping-object)
and [CreateProcessW contract](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw).

## Validation

[baseline-readiness.json](baseline-readiness.json) retains the results and limits.
The final native Windows matrix passed all 12 scenarios using the unchanged
official 1.31.0 bootstrapper and owned HelloWorld executables. In the slow case,
the primary thread was positively observed suspended after the 30-second notice;
the 32-second mod completed before the native application ran. Failure, process
exit, cancellation, missing bootstrapper, legacy ready/loading, deferred status,
unsupported protocol, and injection-disabled launch are covered. The two WPF
cases exercised actual rendered dialogs and normal completion/cancel paths.

All 15 new Windows unit cases passed, including 2000 mapping probe/open/close
cycles without forced GC, legacy layout, bounded Unicode failure text, and
readiness outcomes. The broader rerun was not clean: 59/60 existing loader/IO
tests passed, with `LnlServerHost.LoadedModsCount` failing in the combined group;
the local updater group crashed in dictionary snapshotting on a watcher thread.
The affected loopback test and all three updater tests passed separately. Those
isolated passes do not erase the combined failures. Watcher implementation is
unchanged and remains a separate plan item.
**Resolved later:** the updater-group crash went away with the watcher/snapshot rewrite (`1168e621`; combined 74/74). The loopback `LoadedModsCount` timeout was a test-fixture race: the fixture sent before its asynchronous connection completed (`d5436de1` here, `72723ce` in Reloaded.Messaging); corrected-fixture regressions then passed 79/79, and the final Phase 1 run passed all 228.

The Linux 45-case/five-sample suite completed all 225 measurements. Some other
host/VM work overlapped, so no controlled speed comparison is claimed. The owned
P3R/Femc workload completed all 22 mods under Proton/.NET 9.0.10 in 4424 ms; its
diagnostic trace distinguishes readiness from the following 40 ms GC region.
No gameplay or mod UI validation was required. Original game files were not
replaced; the owned prefix's official loader path was restored afterward.

Limits: the real protected-game delayed startup path was not exercised; deferred
protocol behavior was tested synthetically. Old loader versions cannot report
failure distinctly. Failures before managed status publication may require user
cancellation. Runtime tests are x64; x86 compilation succeeded through the existing
dual-build target. No real asset workload exceeded 30 seconds.

**Since closed:** the .NET 11 migration ran the loader suite, including the 11 readiness cases, natively at
x86: 81/81 passed ([NET11-MIGRATION.md](NET11-MIGRATION.md)). Pre-managed bootstrapper failures are addressed
on branch `fix/bootstrapper-failure-status`: the bootstrapper publishes a failed status, with its error text, before
.NET starts. Built with clang-cl and xwin's MSVC/SDK files, then tested natively on x64 against the official 1.31.0
bootstrapper ([baseline-bootstrapper-failure.json](baseline-bootstrapper-failure.json)):

| Case | Official 1.31.0 | Fixed |
|---|---|---|
| Runtime config names an absent .NET | Game crashes (uncaught exception); launcher reports only an early exit | Fails in about 1 s with "Failed to load .NET Core Runtime" |
| Loader DLL missing | Launcher waits indefinitely after the error box (probe timeout at 65 s) | Fails in under 0.2 s with the bootstrapper's message |
| Managed failure, no injection (controls) | Pass | Pass |

Reproduce with `prepare-readiness.py --bootstrapper <dll> --bootstrapper-release <release name or local build description>
--runtime <private runtime> --runtime-version <its version> --cases bootstrap-runtime bootstrap-config failure no-injection`.
The two version flags default to 9.0.23 and 1.31.0; pass the real values, or the recorded provenance will be wrong. The x86 build was linked but not run.

## Reproduction

Build the launcher, loader and test project using the repository's memory-capped
build commands. Tests use the existing private Windows runtime/VSTest bundle via
`prepare-windows-unit.py` and `run-windows-unit.ps1`. Select the new classes with
`FullyQualifiedName~LoaderReadinessTests|FullyQualifiedName~LoaderMappingOwnershipTests`.

For the full native matrix, publish these separately from `source`, each in a
capped scope:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet publish Reloaded.Mod.Loader/Reloaded.Mod.Loader.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -p:Platform=AnyCPU -p:PlatformTarget=x64 -p:GeneratePackageOnBuild=false -p:PublishReadyToRun=true -o ../artifacts/performance/readiness/loader
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet publish Reloaded.Mod.Performance.EndToEnd/Reloaded.Mod.Performance.EndToEnd.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -p:Platform=AnyCPU -p:PlatformTarget=x64 -p:GeneratePackageOnBuild=false -o ../artifacts/performance/readiness/end-to-end
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G dotnet publish Reloaded.Mod.Performance.Fixtures/State/State.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -o ../artifacts/performance/readiness/state-fixture
```

Then, from the repository root, with the Phase 0 private runtime/bootstrapper,
hooks and generator artifacts already staged:

```sh
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python tools/performance/prepare-readiness.py --completion unused-results.json
systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G python tools/performance/winboat.py --share artifacts/performance/readiness --script run-windows-readiness.ps1 --completion unused-results.json --timeout 600
```

The state fixture is deliberately named like the loader in its own output folder;
it only publishes synthetic protocol outcomes into the owned target. Never deploy
it into a normal game installation. Scripts refuse existing guest profiles and
remove only their marked profiles, scratch directory and owned processes. They
do not install global runtimes, change firewall rules, or send reports.
