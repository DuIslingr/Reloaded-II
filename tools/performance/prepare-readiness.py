#!/usr/bin/env python3
"""Bundle owned Windows readiness probes and private runtime dependencies."""
import argparse
import hashlib
import json
import pathlib
import shutil
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--completion', default='readiness-results.json')
parser.add_argument('--cases', nargs='+', default=['no-injection', 'injection-failure', 'failure', 'exit', 'cancel',
    'deferred', 'legacy-ready', 'legacy-loading', 'unsupported', 'slow', 'ui-ready', 'ui-cancel'])
args = parser.parse_args()
root = pathlib.Path(__file__).resolve().parents[2]
out = root / 'artifacts/performance/readiness'
previous = root / 'artifacts/performance/windows-remaining'
shutil.copy2(root / 'source/Reloaded.Mod.Loader.Tests/HelloWorld64.exe', out / 'end-to-end/HelloWorld64.exe')
trees = {'end-to-end': out / 'end-to-end', 'loader': out / 'loader', 'state-fixture': out / 'state-fixture',
         'portable': root / 'artifacts/performance/winboat-transfer/portable', 'hooks': previous / 'hooks',
         'dotnet': previous / 'dotnet', 'app-local-vc': previous / 'app-local-vc'}
with zipfile.ZipFile(out / 'readiness.zip.pending', 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
    for label, directory in trees.items():
        if not directory.is_dir(): raise FileNotFoundError(directory)
        for path in sorted(directory.rglob('*')):
            if path.is_file(): archive.write(path, pathlib.PurePosixPath(label) / path.relative_to(directory))
    bootstrapper = previous / 'official/release/Loader/X64/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll'
    archive.write(bootstrapper, 'official/Loader/X64/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll')
(out / 'readiness.zip.pending').replace(out / 'readiness.zip')
sources = [p for folder in ['Reloaded.Mod.Launcher.Lib/Utility', 'Reloaded.Mod.Loader.IPC',
                           'Reloaded.Mod.Performance.EndToEnd', 'Reloaded.Mod.Performance.Fixtures/Slow',
                           'Reloaded.Mod.Performance.Fixtures/State']
           for p in (root / 'source' / folder).glob('*.cs')]
sources += [root / 'source/Reloaded.Mod.Loader/EntryPoint.cs', pathlib.Path(__file__),
            root / 'tools/performance/run-windows-readiness.ps1']
manifest = {'sha256': hashlib.sha256((out / 'readiness.zip').read_bytes()).hexdigest(),
            'sourceHashes': {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sources},
            'binaryHashes': {label: hashlib.sha256(path.read_bytes()).hexdigest() for label, path in {
                'loader': out / 'loader/Reloaded.Mod.Loader.dll',
                'launcherLib': out / 'end-to-end/Reloaded.Mod.Launcher.Lib.dll',
                'launcher': out / 'end-to-end/Reloaded-II.dll',
                'probe': out / 'end-to-end/Reloaded.Mod.Performance.EndToEnd.dll',
                'officialBootstrapper': bootstrapper}.items()},
            'privateRuntime': '9.0.23', 'officialBootstrapperRelease': '1.31.0'}
(out / 'readiness-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
(out / 'readiness-options.json').write_text(json.dumps(vars(args), indent=2) + '\n')
shutil.copy2(root / 'tools/performance/run-windows-readiness.ps1', out / 'run-windows-readiness.ps1')
print(f'Prepared {(out / "readiness.zip").stat().st_size / 1e6:.1f} MB')
