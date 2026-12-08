#!/usr/bin/env python3
"""Package published test runners for the narrow RDP drive share."""
import argparse
import hashlib
import json
import pathlib
import shutil
import subprocess
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--smoke", action="store_true")
parser.add_argument("--share", type=pathlib.Path, default=ROOT / "artifacts/performance/winboat-transfer")
args = parser.parse_args()
share = args.share.resolve()
for directory, exe in [("portable", "Reloaded.Mod.Performance.exe"), ("windows", "Reloaded.Mod.Performance.Windows.exe")]:
    if not (share / directory / exe).is_file():
        parser.error(f"Publish {directory} first")
archive = share / "bundle.zip"
with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as bundle:
    for directory in ["portable", "windows"]:
        for path in sorted((share / directory).rglob("*")):
            if path.is_file():
                bundle.write(path, path.relative_to(share))
sources = [ROOT / "source/Reloaded.Mod.Performance/Program.cs", ROOT / "source/Reloaded.Mod.Performance.Windows/Program.cs",
           ROOT / "source/Reloaded.Mod.Performance.Fixtures/Mod.cs", ROOT / "tools/performance/run-windows.ps1"]
manifest = {
    "sourceCommit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
    "sha256": hashlib.sha256(archive.read_bytes()).hexdigest(),
    "harnessSourceSha256": {str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sources}
}
(share / "bundle.json").write_text(json.dumps(manifest, indent=2) + "\n")
shutil.copy2(ROOT / "tools/performance/run-windows.ps1", share / "run-windows.ps1")
options = {"completion": "smoke.json" if args.smoke else "baseline.json", "samples": 1 if args.smoke else 5,
           "sizes": [50] if args.smoke else [50, 200, 500], "profiles": ["metadata"] if args.smoke else ["clean", "metadata", "malformed", "large"],
           "includePortable": True, "includeWindows": True, "smoke": args.smoke}
(share / "options.json").write_text(json.dumps(options, indent=2) + "\n")
print(f"Prepared {archive.stat().st_size / 1e6:.1f} MB bundle; completion {options['completion']}")
