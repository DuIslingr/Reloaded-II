#!/usr/bin/env python3
"""Bundle existing Windows tests with a private runtime and VSTest console."""
import hashlib
import json
import pathlib
import shutil
import subprocess
import zipfile

root = pathlib.Path(__file__).resolve().parents[2]
prepared = root / 'artifacts/performance/windows-remaining'
out = root / 'artifacts/performance/windows-unit'
out.mkdir(parents=True, exist_ok=True)
trees = {'tests': root / 'source/Output/Tests', 'dotnet': prepared / 'dotnet',
         'test-platform': prepared / 'test-platform', 'app-local-vc': prepared / 'app-local-vc'}
with zipfile.ZipFile(out / 'unit.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
    for label, folder in trees.items():
        if not folder.is_dir():
            raise FileNotFoundError(folder)
        for path in sorted(folder.rglob('*')):
            if path.is_file():
                archive.write(path, pathlib.PurePosixPath(label) / path.relative_to(folder))
manifest = {'sourceCommit': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=root, text=True).strip(),
            'sha256': hashlib.sha256((out / 'unit.zip').read_bytes()).hexdigest(),
            'testAssemblySha256': hashlib.sha256((trees['tests'] / 'Reloaded.Mod.Loader.Tests.dll').read_bytes()).hexdigest(),
            'scriptSha256': hashlib.sha256((root / 'tools/performance/run-windows-unit.ps1').read_bytes()).hexdigest(),
            'testPlatformVersion': '17.11.1', 'privateRuntimeVersion': '9.0.23'}
(out / 'unit-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
(out / 'unit-options.json').write_text(json.dumps({'completion': 'unit-results.json'}, indent=2) + '\n')
shutil.copy2(root / 'tools/performance/run-windows-unit.ps1', out / 'run-windows-unit.ps1')
print(f"Prepared {(out / 'unit.zip').stat().st_size / 1e6:.1f} MB")
