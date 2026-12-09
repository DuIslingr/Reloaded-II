#!/usr/bin/env python3
"""Bundle both shipping IO variants' isolated tests with the existing private Windows tools."""
import argparse
import hashlib
import json
import pathlib
import shutil
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--completion', default='windows-tests-01.json')
parser.add_argument('--share', type=pathlib.Path, help='Artifact folder containing tests-net7 and tests-net5')
args = parser.parse_args()
root = pathlib.Path(__file__).resolve().parents[2]
out = args.share.resolve() if args.share else root / 'artifacts/performance/bounded-io'
previous = root / 'artifacts/performance/windows-remaining'
sha = lambda path: hashlib.sha256(path.read_bytes()).hexdigest()
trees = {label: out / label for label in ['tests-net7', 'tests-net5']}
trees.update({'dotnet': previous / 'dotnet', 'test-platform': previous / 'test-platform'})
variants = {}
for label in ['tests-net7', 'tests-net5']:
    io = trees[label] / 'Reloaded.Mod.Loader.IO.dll'
    target = '.NETCoreApp,Version=v' + ('7.0' if label == 'tests-net7' else '5.0')
    if target.encode() not in io.read_bytes():
        raise ValueError(f'{label} does not contain the expected shipping IO target: {target}')
    variants[label] = {'ioTarget': target, 'ioSha256': sha(io),
                       'testsSha256': sha(trees[label] / 'Reloaded.Mod.Loader.IO.Tests.dll')}
with zipfile.ZipFile(out / 'io-tests.zip.pending', 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
    for label, folder in trees.items():
        if not folder.is_dir():
            raise FileNotFoundError(folder)
        for path in sorted(folder.rglob('*')):
            if path.is_file():
                archive.write(path, pathlib.PurePosixPath(label) / path.relative_to(folder))
(out / 'io-tests.zip.pending').replace(out / 'io-tests.zip')
manifest = {'sha256': sha(out / 'io-tests.zip'), 'privateRuntime': '9.0.23',
            'testPlatform': '17.11.1', 'variants': variants}
(out / 'io-tests-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
(out / 'io-tests-options.json').write_text(json.dumps({'completion': args.completion}) + '\n')
shutil.copy2(root / 'tools/performance/run-windows-bounded-io.ps1', out / 'run-windows-bounded-io.ps1')
print(f'Prepared {(out / "io-tests.zip").stat().st_size / 1e6:.1f} MB')
