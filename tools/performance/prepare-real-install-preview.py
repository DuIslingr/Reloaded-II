#!/usr/bin/env python3
"""Bundle matched real-install preview runners; preserve the owned data tree outside the archive."""
import argparse
import hashlib
import json
import pathlib
import shutil
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--share', type=pathlib.Path, required=True)
parser.add_argument('--completion', required=True)
args = parser.parse_args()
share = args.share.resolve()
repo = pathlib.Path(__file__).resolve().parents[2]
if not (share / 'installation/.reloaded-real-preview-owned').is_file():
    parser.error('Requires an owned installation copy.')
if pathlib.Path(args.completion).name != args.completion or (share / args.completion).exists():
    parser.error('Completion must be an unused filename.')
archive = share / 'real-preview-runners.zip'
libraries = {}
with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as bundle:
    for variant in ['before', 'after']:
        folder = share / (variant + '-build/publish')
        if not (folder / 'Reloaded.Mod.Performance.Windows.exe').is_file():
            raise FileNotFoundError(folder)
        libraries[variant] = hashlib.sha256((folder / 'Reloaded.Mod.Launcher.Lib.dll').read_bytes()).hexdigest()
        for path in sorted(folder.rglob('*')):
            if path.is_file():
                bundle.write(path, pathlib.PurePosixPath(variant) / path.relative_to(folder))
manifest = {'sha256': hashlib.sha256(archive.read_bytes()).hexdigest(), 'launcherLibrarySha256': libraries,
            'source': 'Matched source snapshots differ only in preview regex materialization; same current IO/config changes and real data.'}
(share / 'real-preview-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
count = sum(1 for _ in (share / 'installation/Mods').rglob('ModConfig.json'))
(share / 'real-preview-options.json').write_text(json.dumps({'completion': args.completion, 'configCount': count}) + '\n')
shutil.copy2(repo / 'tools/performance/run-real-install-preview.ps1', share / 'run-real-install-preview.ps1')
print(f'Prepared {archive.stat().st_size / 1e6:.1f}MB runner bundle; {count} real mod configs; no mod payloads copied into archive.')
