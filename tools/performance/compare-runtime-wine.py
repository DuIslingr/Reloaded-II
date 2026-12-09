#!/usr/bin/env python3
"""Alternate private launcher and real-preview candidates in fresh Wine processes.

Prepare client10/client11, net10/preview and net11/preview under the comparison
root first. The client fixture must be a separate, rebased, owned clone.
"""
import argparse
import json
import os
import pathlib
import re
import shutil
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--comparison', type=pathlib.Path, required=True)
parser.add_argument('--preview-installation', type=pathlib.Path, required=True)
parser.add_argument('--name', default='runtime', help='Unused simple run name for preserving failed attempts.')
args = parser.parse_args()
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.name):
    parser.error('Run name must be simple.')
base = args.comparison.resolve()
root = base / 'wine-client'
preview = args.preview_installation.resolve()
if not (base / '.reloaded-runtime-comparison-owned').is_file() or not (root / '.reloaded-client-stress-owned').is_file():
    parser.error('Requires owned comparison and independently rebased client fixture.')
if not (preview / '.reloaded-real-preview-owned').is_file():
    parser.error('Preview requires an owned real installation copy.')
order = ['10', '11', '11', '10', '10', '11', '11', '10', '10', '11']
manifest = {'order': order, 'warmup': ['10', '11'], 'rows': [],
            'method': 'Fresh processes; warm filesystem; no cache flush; stop other builds and tests before timing.'}
manifest_path = base / ('wine-comparison-' + args.name + '.json')
if manifest_path.exists():
    parser.error('Comparison already exists; preserve previous evidence.')

def win(path):
    return 'Z:' + str(path).replace('/', '\\')

def idle():
    for proc in pathlib.Path('/proc').glob('[0-9]*'):
        try:
            if os.fsencode('STEAM_COMPAT_DATA_PATH=' + str(root / 'compat')) in (proc / 'environ').read_bytes().split(b'\0'):
                raise RuntimeError('Owned prefix is still running; refusing to stage binaries.')
        except OSError:
            pass

def save():
    manifest_path.write_text(json.dumps(manifest, indent=2) + '\n')

repo = pathlib.Path(__file__).resolve().parents[2]
for index, variant in enumerate(['10', '11', *order]):
    idle()
    label = args.name + '-' + ('warmup-' if index < 2 else 'sample-') + str(index) + '-net' + variant
    source = base / ('client' + variant) / 'publish'
    config = json.loads((source / 'Reloaded-II.runtimeconfig.json').read_text())
    version = '10.0.16' if variant == '10' else '11.0.1'
    if not all(f['version'] == version for f in config['runtimeOptions']['includedFrameworks']):
        raise ValueError('Candidate is not self-contained with the pinned runtime.')
    for path in source.rglob('*'):
        if path.is_file():
            destination = root / 'installation' / path.relative_to(source)
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, destination)
    layout = base / (label + '-layout')
    subprocess.run(['python', str(repo / 'tools/performance/run-wine-client-profile.py'),
                    '--root', str(root), '--output', str(layout), '--layout-only'], check=True)
    preview_output = base / (label + '-preview')
    # Windows console output isn't always forwarded by Proton. Use the probe's
    # explicit output argument, which must remain beside its owned data tree.
    preview_json = preview.parent / ('runtime-comparison-' + label + '.json')
    if preview_json.exists():
        raise FileExistsError(preview_json)
    subprocess.run(['python', str(repo / 'tools/performance/run-runtime-wine.py'), '--root', str(root),
                    '--program', str(base / ('net' + variant) / 'preview/Reloaded.Mod.Performance.Windows.exe'),
                    '--output', str(preview_output), '--', 'preview-install', win(preview), win(preview_json)], check=True)
    data = json.loads(preview_json.read_text())
    shutil.copy2(preview_json, preview_output / 'preview.json')
    if len(data['rows']) != 47:
        raise ValueError('Real mod fixture count changed')
    row = {'index': index, 'variant': variant, 'version': version, 'warmup': index < 2,
           'layout': str(layout.relative_to(base)), 'preview': str(preview_output.relative_to(base))}
    manifest['rows'].append(row)
    save()
    print(json.dumps(row), flush=True)
manifest['completed'] = True
save()
