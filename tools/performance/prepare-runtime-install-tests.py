#!/usr/bin/env python3
"""Bundle isolated installer tests and harmless worker with existing private Windows tools."""
import argparse
import hashlib
import json
import pathlib
import shutil
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--completion', default='windows-tests-01.json')
args = parser.parse_args()
root = pathlib.Path(__file__).resolve().parents[2]
out = root / 'artifacts/performance/runtime-install'
previous = root / 'artifacts/performance/windows-remaining'
trees = {'tests': root / 'source/Reloaded.Mod.Installer.DependencyInstaller.Tests/bin/Release/net9.0',
         'worker': out / 'worker', 'dotnet': previous / 'dotnet', 'test-platform': previous / 'test-platform'}
for label, folder in trees.items():
    if not folder.is_dir():
        raise SystemExit(f'Missing {label} directory: {folder}')
with zipfile.ZipFile(out / 'installer-tests.zip.pending', 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
    for label, folder in trees.items():
        for path in sorted(folder.rglob('*')):
            if path.is_file() and not (label == 'worker' and path.suffix not in ['.dll', '.json', '.pdb']):
                archive.write(path, pathlib.PurePosixPath(label) / path.relative_to(folder))
(out / 'installer-tests.zip.pending').replace(out / 'installer-tests.zip')
manifest = {'sha256': hashlib.sha256((out / 'installer-tests.zip').read_bytes()).hexdigest(),
            'testAssemblySha256': hashlib.sha256((trees['tests'] / 'Reloaded.Mod.Installer.DependencyInstaller.Tests.dll').read_bytes()).hexdigest(),
            'installerAssemblySha256': hashlib.sha256((trees['tests'] / 'Reloaded.Mod.Installer.DependencyInstaller.dll').read_bytes()).hexdigest(),
            'workerSha256': hashlib.sha256((trees['worker'] / 'Installer.dll').read_bytes()).hexdigest(),
            'privateRuntime': '9.0.23'}
(out / 'installer-tests-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
(out / 'installer-tests-options.json').write_text(json.dumps(vars(args)) + '\n')
shutil.copy2(root / 'tools/performance/run-windows-runtime-install.ps1', out / 'run-windows-runtime-install.ps1')
print(f'Prepared {(out / "installer-tests.zip").stat().st_size / 1e6:.1f} MB')
