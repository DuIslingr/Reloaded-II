#!/usr/bin/env python3
"""Compare the old host-only .NET 11 candidate with the full migration in Wine.

Requires the earlier owned comparison fixture and both self-contained candidates.
Runs settings/layout and local real-mod previews only; downloads no mods.
"""
import argparse
import hashlib
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--comparison', type=pathlib.Path, required=True)
parser.add_argument('--preview-installation', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
parser.add_argument('--after-directory', type=pathlib.Path, help='Directory containing the new client/ and preview/ publishes inside the comparison root.')
parser.add_argument('--name', default='net11-migration', help='Unused simple prefix for raw captures.')
args = parser.parse_args()
base, preview, output = args.comparison.resolve(), args.preview_installation.resolve(), args.output.resolve()
root = base / 'wine-client'
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.name):
    parser.error('Capture prefix must be simple.')
if output.exists() or not (base / '.reloaded-runtime-comparison-owned').is_file() or not (root / '.reloaded-client-stress-owned').is_file():
    parser.error('Requires the owned comparison fixture and an unused output file.')
if not (preview / '.reloaded-real-preview-owned').is_file():
    parser.error('Requires an owned real installation copy.')
after = (args.after_directory or base / 'net11-migration').resolve()
if not after.is_relative_to(base):
    parser.error('New candidates must remain inside the owned comparison root.')
clients = {'before': base / 'client11/publish', 'after': after / 'client'}
probes = {'before': base / 'net11/preview', 'after': after / 'preview'}
result = {'method': 'Both use .NET 11.0.1; before retains older app-library TFMs. Fresh processes, warm files, one warmup each, five balanced measured runs each. No forced GC/cache flushing; no other local builds/tests during timing.',
          'rows': [], 'candidates': {}}
for name, folder in clients.items():
    config = json.loads((folder / 'Reloaded-II.runtimeconfig.json').read_text())
    if not all(f['version'] == '11.0.1' for f in config['runtimeOptions']['includedFrameworks']):
        raise ValueError('Both candidates must be self-contained on .NET 11.0.1.')
    if not (probes[name] / 'Reloaded.Mod.Performance.Windows.exe').is_file():
        raise FileNotFoundError(probes[name])
    result['candidates'][name] = {'launcherLibrarySha256': hashlib.sha256((folder / 'Reloaded.Mod.Launcher.Lib.dll').read_bytes()).hexdigest(),
                                'ioLibrarySha256': hashlib.sha256((folder / 'Reloaded.Mod.Loader.IO.dll').read_bytes()).hexdigest()}
repo = pathlib.Path(__file__).resolve().parents[2]
order = ['before', 'after', 'after', 'before', 'before', 'after', 'after', 'before', 'before', 'after']
for index, name in enumerate(['before', 'after', *order]):
    for proc in pathlib.Path('/proc').glob('[0-9]*'):
        try:
            if os.fsencode('STEAM_COMPAT_DATA_PATH=' + str(root / 'compat')) in (proc / 'environ').read_bytes().split(b'\0'):
                raise RuntimeError('Owned prefix is still running.')
        except OSError:
            pass
    label = args.name + '-' + str(index) + '-' + name
    for path in clients[name].rglob('*'):
        if path.is_file():
            dest = root / 'installation' / path.relative_to(clients[name])
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, dest)
    layout, probe = base / (label + '-layout'), base / (label + '-preview')
    subprocess.run([sys.executable, str(repo / 'tools/performance/run-wine-client-profile.py'), '--root', str(root),
                    '--output', str(layout), '--layout-only'], check=True)
    preview_json = preview.parent / (label + '.json')
    if preview_json.exists():
        raise FileExistsError(preview_json)
    win = lambda p: 'Z:' + str(p).replace('/', '\\')
    subprocess.run([sys.executable, str(repo / 'tools/performance/run-runtime-wine.py'), '--root', str(root),
                    '--program', str(probes[name] / 'Reloaded.Mod.Performance.Windows.exe'), '--output', str(probe),
                    '--', 'preview-install', win(preview), win(preview_json)], check=True)
    data = json.loads(preview_json.read_text())
    if len(data['rows']) != 47:
        raise ValueError('The real mod fixture count changed.')
    shutil.copy2(preview_json, probe / 'preview.json')
    result['rows'].append({'index': index, 'variant': name, 'warmup': index < 2,
                           'layout': str(layout.relative_to(base)), 'preview': str(probe.relative_to(base))})
    output.write_text(json.dumps(result, indent=2) + '\n')
    print(label, flush=True)
result['completed'] = True
output.write_text(json.dumps(result, indent=2) + '\n')
