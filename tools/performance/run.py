#!/usr/bin/env python3
"""Run Phase 0 macrobenchmarks in separate, bounded processes; build first."""
import argparse, datetime, json, os, pathlib, platform, statistics, subprocess, tempfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--dll", type=pathlib.Path, default=ROOT / "source/Reloaded.Mod.Performance/bin/x64/Release/net11.0/Reloaded.Mod.Performance.dll")
parser.add_argument("--dotnet", default="dotnet", help="Runtime host, including a private runtime; SDK metadata still comes from the installed SDK.")
parser.add_argument("--output", type=pathlib.Path, required=True)
parser.add_argument("--samples", type=int, default=5)
parser.add_argument("--sizes", type=int, nargs="+", default=[50, 200, 500])
parser.add_argument("--profiles", nargs="+", choices=["clean", "metadata", "malformed", "large"], default=["clean", "metadata", "malformed", "large"])
parser.add_argument("--fixture-parent", type=pathlib.Path, default=ROOT / "artifacts/performance/fixtures", help="Use the storage being assessed; default is the repository filesystem, not /tmp.")
parser.add_argument("--smoke", action="store_true", help="One 50-mod fixture; validate every case, not a baseline.")
args = parser.parse_args()
if args.samples < 1 or not args.dll.is_file() or any(n < 1 or n > 5000 for n in args.sizes):
    parser.error("Build the harness first and choose samples >= 1.")
if args.smoke:
    args.samples, args.sizes, args.profiles = 1, [50], ["metadata"]
cases = {
    "clean": ["discovery", "double-discovery", "dependencies", "sort", "app-list", "refresh", "services", "runtime-enumeration"],
    "metadata": ["discovery", "refresh"],
    "malformed": ["discovery", "double-discovery"],
    "large": ["discovery", "services", "runtime-enumeration"],
}
if args.smoke:
    cases["metadata"] = cases["clean"]
result = {
    "timestampUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
    "sourceCommit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
    "sdk": subprocess.check_output(["dotnet", "--version"], text=True).strip(),
    "runtimeHost": args.dotnet,
    "machine": platform.machine(), "platform": platform.platform(), "cpu": platform.processor(),
    "method": "Fresh child process per sample. Stopwatch excludes process launch, fixture generation and case setup; first measured call includes remaining JIT/type initialization. Generated fixtures warm filesystem caches. No cache flushing or forced GC. Allocation is process-wide managed bytes, not peak RSS.",
    "samplesPerCase": args.samples, "smokeOnly": args.smoke, "rows": []
}
def run(arguments, root, timeout=30, check=True):
    env = os.environ.copy()
    # Keep any path defaults inside our owned fixture, never the user's Reloaded config.
    env["XDG_CONFIG_HOME"] = str(root / "isolated-config")
    env["APPDATA"] = str(root / "isolated-config")
    env["LOCALAPPDATA"] = str(root / "isolated-local")
    return subprocess.run([args.dotnet, str(args.dll.resolve()), *arguments], env=env,
                          text=True, capture_output=True, check=check, timeout=timeout)

args.fixture_parent.mkdir(parents=True, exist_ok=True)
result["fixtureStorage"] = str(args.fixture_parent.relative_to(ROOT)) if args.fixture_parent.is_relative_to(ROOT) else str(args.fixture_parent)
if pathlib.Path("/proc/cpuinfo").exists():
    result["cpu"] = next((line.split(":", 1)[1].strip() for line in pathlib.Path("/proc/cpuinfo").read_text().splitlines() if line.startswith("model name")), result["cpu"])
with tempfile.TemporaryDirectory(prefix="reloaded-phase0-", dir=args.fixture_parent) as temporary:
    parent = pathlib.Path(temporary)
    for n in args.sizes:
        for profile in args.profiles:
            fixture = parent / f"mods-{n}-{profile}"
            generated = json.loads(run(["generate", str(fixture), str(n), profile], fixture).stdout)
            for case in cases[profile]:
                # One fresh-process run discarded; warms files, not the measured process's JIT.
                run(["measure", str(fixture), case], fixture)
                samples = [json.loads(run(["measure", str(fixture), case], fixture).stdout) for _ in range(args.samples)]
                expected = {"discovery": n, "double-discovery": 2*n, "dependencies": n-(n+9)//10,
                            "sort": n, "app-list": n, "refresh": n, "services": 2*n+1, "runtime-enumeration": 1}[case]
                if any(s["resultCount"] != expected for s in samples):
                    raise AssertionError((n, profile, case, expected, samples))
                if case == "refresh":
                    expected_notifications = 0
                    if any(s["notifications"] != expected_notifications for s in samples):
                        raise AssertionError(("Unexpected refresh behavior; reassess equality", samples))
                ms = [s["elapsedMs"] for s in samples]
                row = {"mods": n, "profile": profile, "case": case, "fixtureFiles": generated["files"],
                       "medianMs": statistics.median(ms), "minMs": min(ms), "maxMs": max(ms),
                       "medianAllocatedBytes": statistics.median(s["allocatedBytes"] for s in samples),
                       "samples": samples}
                result["rows"].append(row)
                print(f"{n:3} {profile:9} {case:20} {row['medianMs']:10.3f} ms  {row['medianAllocatedBytes']:12,.0f} B", flush=True)
    # A separate bounded repro for the unbounded not-found retry. Never leave the child alive.
    try:
        probe = run(["measure", str(fixture), "missing-open"], fixture, timeout=2, check=False)
        if probe.returncode != 0 or "System.IO.FileNotFoundException" not in probe.stderr or json.loads(probe.stdout)["resultCount"] != 1:
            raise AssertionError(("Expected missing-file failure", probe.returncode, probe.stderr))
        result["missingOpenProbe"] = {"timedOut": False, "exitCode": probe.returncode,
                                      "exception": "System.IO.FileNotFoundException", "childTerminated": True,
                                      "result": json.loads(probe.stdout)}
    except subprocess.TimeoutExpired:
        result["missingOpenProbe"] = {"timedOut": True, "timeoutSeconds": 2, "childTerminated": True}
    probe = run(["measure", str(fixture), "runtime-install-null"], fixture)
    result["runtimeInstallerNullProbe"] = {"result": json.loads(probe.stdout), "exception": probe.stderr.replace(str(ROOT), "<repo>")}
args.output.parent.mkdir(parents=True, exist_ok=True)
args.output.write_text(json.dumps(result, indent=2) + "\n")
print(f"Saved {args.output}", flush=True)
