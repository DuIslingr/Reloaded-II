# Phase 1 validation and upstream review index

The validated changes are merged into the fork’s `master`. This index defines the review units and records the remaining compatibility boundaries. See [validation results](phase1-validation.json), [final Linux baselines](baseline-phase1-final.json), and [detailed findings](../../PERF-FINDINGS.md).

## Validation

- 228 distinct native Windows tests passed; four Linux-only cases skipped. The separate x86 Unicode recycle/restore probe passed.
- IO tests passed against net5 and net7: 91 passed and four Windows-specific skips per target. Four Linux trash cases passed.
- All 225 macro samples completed across 45 rows. Unchanged refreshes emitted zero collection notifications.
- The owned 22-mod Persona 3 Reload/Femc instance reported readiness and completed loader initialization. This verifies loader startup; existing mod diagnostics and gameplay are outside scope.
- The original backup retained all 5,879 size/mtime records and 49 config hashes. Owned test prefixes are idle.

## Compatibility boundaries

| Work | Current behavior | Follow-up |
| --- | --- | --- |
| Trash under Wine | Unavailable with an explicit error; permanent deletion is separately selected and confirmed. The unsuccessful host-trash experiment was removed. | Deferred at the owner’s request to the native Linux work. Windows recycle and the same-filesystem Linux trash helper are validated. |
| Shared launcher ReadyToRun | AnyCPU managed files remain shared by the x86/x64 apphosts. The x86 control rejected an x64 R2R overlay, even with R2R disabled. | Per-architecture packaging must preserve portable paths, native assets, protocol handlers and updates. See [experiment](baseline-launcher-r2r-compatibility.json). |
| Identity-changing exports | Reflection caching, direct lookup and same-identity retention are implemented. Identity-changing providers retain their second load. | The later ALC/library audit must preserve dependency isolation, shared API identities and unload behavior. |

WindowsDesktop support and the console contract remain for existing mods. This is a compatibility decision, recorded with the startup GC assessment. Framework migration, the library audit, updater redesign and the full UI rewrite remain later plan stages.

## Review units

Review and land these in dependency order. Each row links focused commit diffs; branch tips also contain earlier integration history. They are review units, not guarantees that every row cherry-picks independently onto unmodified upstream. Keep diagnostic/evidence commits separate when preparing a PR. No upstream PRs or maintainer messages were sent.

The [standalone metadata equality branch](https://github.com/Reloaded-Project/Reloaded-II/compare/master...DuIslingr:codex/upstream-config-metadata-equality) is based directly on upstream `458987f2`; its focused 17-test check passed. Other items need the preceding shared infrastructure or an upstream adaptation.

| Order | Concern | Focused commits |
| --- | --- | --- |
| 1 | 1.1 readiness | [a0c5c68b](https://github.com/DuIslingr/Reloaded-II/commit/a0c5c68b) |
| 2 | F04 installer reliability | [78b5d5a2](https://github.com/DuIslingr/Reloaded-II/commit/78b5d5a2) |
| 3 | 1.4 bounded IO / fail-fast JSON | [e0eebbce](https://github.com/DuIslingr/Reloaded-II/commit/e0eebbce) |
| 4 | F07 JSON metadata equality portion | [30d82f4b](https://github.com/DuIslingr/Reloaded-II/commit/30d82f4b) [71f9331d](https://github.com/DuIslingr/Reloaded-II/commit/71f9331d) |
| 5 | Atomic config snapshots and file coordination | [d6d728b7](https://github.com/DuIslingr/Reloaded-II/commit/d6d728b7) [1168e621](https://github.com/DuIslingr/Reloaded-II/commit/1168e621) [99d4a500](https://github.com/DuIslingr/Reloaded-II/commit/99d4a500) |
| 6 | F19 dispatcher completion | [06e30f80](https://github.com/DuIslingr/Reloaded-II/commit/06e30f80) |
| 7 | F08 background startup catalogs | [17ef788f](https://github.com/DuIslingr/Reloaded-II/commit/17ef788f) |
| 8 | F11 repeated type discovery portion; general identity-changing export double-load remains open | [148ada04](https://github.com/DuIslingr/Reloaded-II/commit/148ada04) [5923e285](https://github.com/DuIslingr/Reloaded-II/commit/5923e285) |
| 9 | 1.5 dependency graph reuse | [9e8b33cc](https://github.com/DuIslingr/Reloaded-II/commit/9e8b33cc) [b6b56c6a](https://github.com/DuIslingr/Reloaded-II/commit/b6b56c6a) |
| 10 | 1.2 initialization-scoped mod discovery | [0f4a9cc9](https://github.com/DuIslingr/Reloaded-II/commit/0f4a9cc9) [f265816c](https://github.com/DuIslingr/Reloaded-II/commit/f265816c) |
| 11 | F09 pruned runtime config discovery | [06d8dd4c](https://github.com/DuIslingr/Reloaded-II/commit/06d8dd4c) [c6bb632c](https://github.com/DuIslingr/Reloaded-II/commit/c6bb632c) |
| 12 | F12 consolidated configured watchers / bounded coalescing / ordered snapshots | [5d926f8e](https://github.com/DuIslingr/Reloaded-II/commit/5d926f8e) [c57da898](https://github.com/DuIslingr/Reloaded-II/commit/c57da898) |
| 13 | F10 type-init networking/async connectivity portion | [b6b7d753](https://github.com/DuIslingr/Reloaded-II/commit/b6b7d753) [56e9e97d](https://github.com/DuIslingr/Reloaded-II/commit/56e9e97d) |
| 14 | Known loopback fixture readiness/lifetime | [d5436de1](https://github.com/DuIslingr/Reloaded-II/commit/d5436de1) [d1a6d265](https://github.com/DuIslingr/Reloaded-II/commit/d1a6d265) |
| 15 | F10 async update dialog metadata / async update-check UIposts | [fd81f88b](https://github.com/DuIslingr/Reloaded-II/commit/fd81f88b) [77e53571](https://github.com/DuIslingr/Reloaded-II/commit/77e53571) |
| 16 | F10 async pack protocol import | [2f6791fd](https://github.com/DuIslingr/Reloaded-II/commit/2f6791fd) [20ad8b65](https://github.com/DuIslingr/Reloaded-II/commit/20ad8b65) |
| 17 | F20 lazy codecs and conditional startup writes | [3e572beb](https://github.com/DuIslingr/Reloaded-II/commit/3e572beb) [f04fd7a4](https://github.com/DuIslingr/Reloaded-II/commit/f04fd7a4) [f97231d8](https://github.com/DuIslingr/Reloaded-II/commit/f97231d8) |
| 18 | F16 deterministic process/PE ownership plus upstream PR960 | [6de7aefd](https://github.com/DuIslingr/Reloaded-II/commit/6de7aefd) [66a5289b](https://github.com/DuIslingr/Reloaded-II/commit/66a5289b) [8145dcac](https://github.com/DuIslingr/Reloaded-II/commit/8145dcac) [dc51e340](https://github.com/DuIslingr/Reloaded-II/commit/dc51e340) [0ac12eac](https://github.com/DuIslingr/Reloaded-II/commit/0ac12eac) |
| 19 | F18 streamed web retry reliability | [25f4db18](https://github.com/DuIslingr/Reloaded-II/commit/25f4db18) [04fc64e6](https://github.com/DuIslingr/Reloaded-II/commit/04fc64e6) |
| 20 | F17 compatible generated serialization for3coreconfigwriters | [a8721dbf](https://github.com/DuIslingr/Reloaded-II/commit/a8721dbf) [b4585a5d](https://github.com/DuIslingr/Reloaded-II/commit/b4585a5d) [5921066c](https://github.com/DuIslingr/Reloaded-II/commit/5921066c) |
| 21 | F17 plugin JSON lookup and runtime metadata in ModUserConfig | [232c5871](https://github.com/DuIslingr/Reloaded-II/commit/232c5871) [3ffad126](https://github.com/DuIslingr/Reloaded-II/commit/3ffad126) [f06a506c](https://github.com/DuIslingr/Reloaded-II/commit/f06a506c) |
| 22 | F21 publishing exclusion preview compiles regexes once | [45d7429c](https://github.com/DuIslingr/Reloaded-II/commit/45d7429c) [a84599be](https://github.com/DuIslingr/Reloaded-II/commit/a84599be) |
| 23 | User-requested real-install preview comparison Windows/Wine | [acb7108a](https://github.com/DuIslingr/Reloaded-II/commit/acb7108a) [7ef35603](https://github.com/DuIslingr/Reloaded-II/commit/7ef35603) |
| 24 | GameBanana bounded/cancelable requests and page size | [7412c036](https://github.com/DuIslingr/Reloaded-II/commit/7412c036) [0e197ba9](https://github.com/DuIslingr/Reloaded-II/commit/0e197ba9) [3eba7d5d](https://github.com/DuIslingr/Reloaded-II/commit/3eba7d5d) |
| 25 | Live-client overlapping index request coalescing | [345e022c](https://github.com/DuIslingr/Reloaded-II/commit/345e022c) [2bea6ec8](https://github.com/DuIslingr/Reloaded-II/commit/2bea6ec8) [b4d198a3](https://github.com/DuIslingr/Reloaded-II/commit/b4d198a3) [43c23fce](https://github.com/DuIslingr/Reloaded-II/commit/43c23fce) |
| 26 | User requested rendered Wine mod downloads and general resource/request profiling; preferred NuGet index readiness fix | [5f003a76](https://github.com/DuIslingr/Reloaded-II/commit/5f003a76) [519ce920](https://github.com/DuIslingr/Reloaded-II/commit/519ce920) [c4125018](https://github.com/DuIslingr/Reloaded-II/commit/c4125018) [0ddd2066](https://github.com/DuIslingr/Reloaded-II/commit/0ddd2066) |
| 27 | NuGet fallback metadata concurrency and cancellation | [b87d9fc8](https://github.com/DuIslingr/Reloaded-II/commit/b87d9fc8) [5a723151](https://github.com/DuIslingr/Reloaded-II/commit/5a723151) |
| 28 | F13 startupGC policy and console/Desktop compatibility assessment | [abb947f1](https://github.com/DuIslingr/Reloaded-II/commit/abb947f1) [ac6aa7af](https://github.com/DuIslingr/Reloaded-II/commit/ac6aa7af) [369f62c4](https://github.com/DuIslingr/Reloaded-II/commit/369f62c4) |
| 29 | F14 conditionalSteammanifestdiscoveryandcallbackreuse | [4ab123f2](https://github.com/DuIslingr/Reloaded-II/commit/4ab123f2) [d700f0c4](https://github.com/DuIslingr/Reloaded-II/commit/d700f0c4) |
| 30 | F10 activemodprotocolasynclifecycle | [d2246e51](https://github.com/DuIslingr/Reloaded-II/commit/d2246e51) [e2a577ef](https://github.com/DuIslingr/Reloaded-II/commit/e2a577ef) |
| 31 | F10 updaterOnApplyruntimeprerequisitesoffdispatcher | [1f2f9792](https://github.com/DuIslingr/Reloaded-II/commit/1f2f9792) [7109dcea](https://github.com/DuIslingr/Reloaded-II/commit/7109dcea) |
| 32 | F15 bounded cached async preview images | [e6784a4b](https://github.com/DuIslingr/Reloaded-II/commit/e6784a4b) [ece0cf45](https://github.com/DuIslingr/Reloaded-II/commit/ece0cf45) [87bec5e8](https://github.com/DuIslingr/Reloaded-II/commit/87bec5e8) |
| 33 | F15 metadata-only configurator availability | [63630af6](https://github.com/DuIslingr/Reloaded-II/commit/63630af6) [11e1e2e9](https://github.com/DuIslingr/Reloaded-II/commit/11e1e2e9) |
| 34 | DPI manifest and opaque-window preference | [50f25439](https://github.com/DuIslingr/Reloaded-II/commit/50f25439) [c0e9501a](https://github.com/DuIslingr/Reloaded-II/commit/c0e9501a) [eb7001ea](https://github.com/DuIslingr/Reloaded-II/commit/eb7001ea) |
| 35 | Safe mod deletion service and per-game list actions | [70a3da09](https://github.com/DuIslingr/Reloaded-II/commit/70a3da09) [5edccba5](https://github.com/DuIslingr/Reloaded-II/commit/5edccba5) [6fcbc695](https://github.com/DuIslingr/Reloaded-II/commit/6fcbc695) |
| 36 | Shared launcher R2R compatibility assessment | [1c79fe18](https://github.com/DuIslingr/Reloaded-II/commit/1c79fe18) |

## Reproducing the checks

All builds/tests on this host use `systemd-run --user --scope -p MemoryMax=8G -p MemorySwapMax=2G`. Native runs use the owned WinBoat wrappers and private runtimes; they do not install system runtimes. `tools/performance/run.py` regenerates the portable matrix after building `Reloaded.Mod.Performance`. Raw TRX, traces and source copies remain under ignored `artifacts/performance/phase1-final` and the per-item directories.

The standalone x86 recovery probe is [TrashInteropProbe.cs](TrashInteropProbe.cs): publish it in an owned `net9.0-windows` console project with `AllowUnsafeBlocks=true`, linking `Launcher.Lib/Utility/WindowsTrash.cs`, with `-r win-x86 --self-contained true`. Its companion [guest runner](run-windows-trash-interop.ps1) verifies the bundle hash and removes only its scratch directory. The probe restores its GUID-owned recycle entry; it never empties the bin.

Historical detailed P3R attribution preparation targets the original source shape at `458987f2` (with readiness instrumentation adapted at `a0c5c68b`). The matched GC preparation targets `1678b896`, immediately before the GC policy change. They intentionally assert exact source markers. The final current-source smoke used only EntryPoint begin/readiness/completion markers, with original/diagnostic hashes retained in the local evidence.
