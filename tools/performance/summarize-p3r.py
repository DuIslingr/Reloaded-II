#!/usr/bin/env python3
"""Extract loader timings from an owned P3R workload without exposing raw logs."""
import argparse
import datetime
import hashlib
import json
import pathlib
import re

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--trial', required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
args = parser.parse_args()
root = args.root.resolve()
if not (root / '.reloaded-p3r-owned').is_file():
    parser.error('Requires an independently staged, marked test root.')
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.trial):
    parser.error('Trial must be a simple directory name.')
trial = root / args.trial
launch = json.loads((trial / 'launch.json').read_text())
logs = root / 'compat/pfx/drive_c/users/steamuser/AppData/Roaming/Reloaded-Mod-Loader-II/Logs'
candidates = []
for path in logs.glob('* ~ P3R.txt'):
    try:
        stamp = datetime.datetime.strptime(path.name.split(' ~ ')[0], '%Y-%m-%d %H.%M.%S')
    except ValueError:
        continue
    # Reloaded log filenames use UTC; text-line timestamps use local time.
    delay = stamp.replace(tzinfo=datetime.timezone.utc).timestamp() - launch['startedUnix']
    if 0 <= delay <= 30:
        candidates.append(path)
if len(candidates) != 1:
    parser.error(f'Expected one log created within 30s of launch, found {len(candidates)}.')
path = candidates[0]
raw = path.read_bytes()
text = raw.decode('utf-8-sig', errors='replace')
mod_id = None
mods = []
timings = {}
for line in text.splitlines():
    match = re.search(r'\[Reloaded\] - AppId\s*:\s*(\S+)', line)
    if match:
        mod_id = match[1]
    match = re.search(r'\[Reloaded\] - LoadTime: (\d+)ms', line)
    if match:
        if mod_id is None:
            parser.error('LoadTime without a preceding mod ID.')
        mods.append({'modId': mod_id, 'prepareAndStartMs': int(match[1])})
        mod_id = None
    match = re.search(r'\[Reloaded\] (.*?) \| Time: (\d+)ms', line)
    if match:
        timings[match[1]] = int(match[2])
    match = re.search(r'\[Reloaded\] Total Loader Initialization Time: (\d+)ms', line)
    if match:
        timings['Total Loader Initialization'] = int(match[1])
if 'Total Loader Initialization' not in timings:
    parser.error('Log does not contain completed initialization.')
if len({m['modId'].lower() for m in mods}) != len(mods):
    parser.error('Repeated mod IDs require manual interpretation.')

# Hooks is initialized before the measured Loading Mods (Total) region.
hooks_id = 'reloaded.sharedlib.hooks'
within_region = sum(m['prepareAndStartMs'] for m in mods if m['modId'].lower() != hooks_id)
outer = timings['Loading Mods (Total)']
result = {
    'trial': args.trial,
    'logSha256': hashlib.sha256(raw).hexdigest(),
    'mode': launch['mode'],
    'modCount': len(mods),
    'timingsMs': timings,
    'modPreparationAndStart': mods,
    'sumPrepareAndStartInsideLoadingModsMs': within_region,
    'loadingModsRegionRemainderMs': outer - within_region,
    'interpretation': [
        'Per-mod timers include preparation, assembly/native loading, Start and synchronous mod-loading notifications.',
        'Hooks setup is asynchronous and overlaps other work; do not add its timer to the total.',
        'The remainder includes discovery, dependency work and final initialized callbacks; it is not isolated loader overhead.',
        'The total excludes bootstrapper/CoreCLR startup and the forced GC after the initialized signal.',
        'Whole-game/scope memory includes native game, graphics and Proton allocations; it is not loader-only memory.',
        'Single diagnostic run, not a statistical performance comparison.'
    ]
}
args.output.write_text(json.dumps(result, indent=2) + '\n')
print(json.dumps({k: result[k] for k in ['trial', 'modCount', 'timingsMs',
      'sumPrepareAndStartInsideLoadingModsMs', 'loadingModsRegionRemainderMs']}))
