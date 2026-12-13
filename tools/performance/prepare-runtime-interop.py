#!/usr/bin/env python3
"""Bundle prepared private runtimes and unchanged existing mod binaries for WinBoat."""
import argparse
import hashlib
import json
import pathlib
import re
import shutil
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--comparison', type=pathlib.Path, required=True)
parser.add_argument('--hooks-mod', type=pathlib.Path, required=True)
parser.add_argument('--loader9', type=pathlib.Path, required=True)
parser.add_argument('--runtime10-x86', type=pathlib.Path, help='Override the prepared .NET 10 x86 runtime directory.')
parser.add_argument('--name', default='native-interop', help='Unused simple output directory name.')
args = parser.parse_args()
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.name):
    parser.error('Output name must be simple.')
base, mod = args.comparison.resolve(), args.hooks_mod.resolve()
if not (base / '.reloaded-runtime-comparison-owned').is_file():
    parser.error('Owned comparison required.')
if not any((parent / '.reloaded-p3r-owned').is_file() for parent in mod.parents):
    parser.error('Use the unchanged hooks mod from the owned game copy.')
out = base / args.name
out.mkdir()
variants = ['net9-x64', 'net10-x64', 'net11-x64', 'net10-x86', 'net11-x86']
mod_hashes = {}
with zipfile.ZipFile(out / 'interop.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
    for variant in variants:
        major, arch = variant.removeprefix('net').split('-')
        runtime = base / ('private' + major + '-' + arch)
        if major == '10' and arch == 'x86' and args.runtime10_x86:
            runtime = args.runtime10_x86.resolve()
        if major != '9':
            manifest = json.loads((runtime / 'manifest.json').read_text())
            if manifest['architecture'] != arch:
                raise ValueError('Runtime architecture mismatch')
            # The runtime must also be the major version this variant is named for.
            if not str(manifest['version']).startswith(major + '.'):
                raise ValueError('Runtime version mismatch: ' + str(manifest['version']) + ' for ' + variant)
        trees = {'dotnet': runtime / 'dotnet',
                 'probe': base / ('probe' + major) / ('publish' if arch == 'x64' else 'publish-x86'),
                 'mod': mod / arch}
        if arch == 'x64':
            trees['loader'] = args.loader9.resolve() if major == '9' else base / ('net' + major) / 'loader'
        for label, directory in trees.items():
            if not directory.is_dir():
                raise FileNotFoundError(directory)
            for path in sorted(directory.rglob('*')):
                if path.is_file():
                    data = path.read_bytes()
                    archive.writestr(zipfile.ZipInfo.from_file(path, str(pathlib.PurePosixPath(variant) / label / path.relative_to(directory))), data, zipfile.ZIP_DEFLATED, 1)
                    if label == 'mod':
                        # Hash the bytes that went into the archive, keyed per variant (the mod folder differs by architecture).
                        mod_hashes[variant + '/' + str(path.relative_to(mod))] = hashlib.sha256(data).hexdigest()
manifest = {'sha256': hashlib.sha256((out / 'interop.zip').read_bytes()).hexdigest(),
            'variants': variants, 'unchangedModFilesSha256': mod_hashes,
            'scope': 'RET assembly on both architectures; own-child process-exit hook on x64 only.'}
(out / 'interop-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
shutil.copy2(pathlib.Path(__file__).with_name('run-runtime-interop.ps1'), out)
print(out)
