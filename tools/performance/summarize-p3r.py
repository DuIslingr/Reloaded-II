#!/usr/bin/env python3
"""Extract loader timings from an owned P3R workload without exposing raw logs."""
import argparse
import collections
import datetime
import hashlib
import json
import math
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
next_launch = float('inf')
for other in root.glob('*/launch.json'):
    stamp = json.loads(other.read_text()).get('startedUnix', 0)
    if stamp > launch['startedUnix']:
        # Log names carry whole seconds only, so compare at whole-second precision.
        next_launch = min(next_launch, math.floor(stamp))
logs = root / 'compat/pfx/drive_c/users/steamuser/AppData/Roaming/Reloaded-Mod-Loader-II/Logs'
candidates = []
for path in logs.glob('* ~ P3R.txt'):
    try:
        stamp = datetime.datetime.strptime(path.name.split(' ~ ')[0], '%Y-%m-%d %H.%M.%S')
    except ValueError:
        continue
    # Reloaded log filenames use UTC; text-line timestamps use local time.
    created = stamp.replace(tzinfo=datetime.timezone.utc).timestamp()
    delay = created - math.floor(launch['startedUnix'])
    if 0 <= delay <= 30 and created < next_launch:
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
trace_path = trial / 'loader-profile.json'
trace = json.loads(trace_path.read_bytes()) if trace_path.exists() else None
trace_complete = trace is not None and any(e['name'] == 'Initialize work complete' for e in trace['events'])
if 'Total Loader Initialization' not in timings and not trace_complete:
    parser.error('Neither the log nor the diagnostic trace contains completed initialization.')
if len({m['modId'].lower() for m in mods}) != len(mods):
    parser.error('Repeated mod IDs require manual interpretation.')

# Hooks is initialized before the measured Loading Mods (Total) region.
hooks_id = 'reloaded.sharedlib.hooks'
within_region = sum(m['prepareAndStartMs'] for m in mods if m['modId'].lower() != hooks_id)
outer = timings.get('Loading Mods (Total)')
outer_source = 'loader log'
if outer is None and trace_complete:
    matches = [e for e in trace['events'] if e['kind'] == 'span' and e['name'] == 'Loading Mods (Total)']
    if len(matches) == 1:
        outer = matches[0]['elapsedMs']
        outer_source = 'diagnostic span; final async log lines were not flushed before scope shutdown'
if outer is None:
    parser.error('Loading Mods (Total) timing is absent.')
result = {
    'trial': args.trial,
    'logSha256': hashlib.sha256(raw).hexdigest(),
    'mode': launch['mode'],
    'modCount': len(mods),
    'timingsMs': timings,
    'loggedInitializationTotalAvailable': 'Total Loader Initialization' in timings,
    'loadingModsRegionMs': outer,
    'loadingModsRegionTimingSource': outer_source,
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
if trace_path.exists():
    trace_raw = trace_path.read_bytes()
    trace = json.loads(trace_raw)
    events = trace['events']

    def one_point(name):
        matches = [e for e in events if e['kind'] == 'point' and e['name'] == name]
        if len(matches) != 1:
            parser.error(f'Expected exactly one profile point: {name}')
        return matches[0]

    first = one_point('Initialize entered')
    signal = one_point('Initialized signal set')
    end = one_point('Initialize work complete')
    spans = [e for e in events if e['kind'] == 'span']
    contexts = [e for e in spans if e['name'] == 'Load mod plugin context']
    stages = collections.defaultdict(list)
    for e in spans:
        if e['name'] not in ['Initialized callback', 'Load mod plugin context', 'Prepare and start mod']:
            stages[e['name']].append(e['elapsedMs'])
    gc = [e for e in spans if e['name'] == 'Post-signal GC region']
    if len(gc) != 1:
        parser.error('Expected exactly one post-signal GC region.')
    result['profile'] = {
        'traceSha256': hashlib.sha256(trace_raw).hexdigest(),
        'runtime': trace['runtime'],
        'signalMs': signal['atMs'], 'workCompleteMs': end['atMs'],
        'postSignalWorkMs': end['atMs'] - signal['atMs'],
        'processAllocatedDeltaBytes': end['allocatedBytes'] - first['allocatedBytes'],
        'stageTimesMs': dict(stages),
        'initializedCallbacks': [{k: e[k] for k in ['owner', 'elapsedMs']} for e in spans
                                 if e['name'] == 'Initialized callback'],
        'postSignalGc': {k: gc[0][k] for k in ['elapsedMs', 'heapBeforeBytes', 'heapAfterBytes', 'gen0', 'gen1', 'gen2']},
        'pluginContexts': {'count': len(contexts), 'cumulativeElapsedMs': sum(e['elapsedMs'] for e in contexts),
                           'countsByMod': dict(collections.Counter(e['owner'] for e in contexts))},
        'assemblyLoadsAfterBegin': trace['assemblyLoadsAfterBegin'],
        'caveats': trace['caveats'],
    }
    resource_path = trial / 'host-resources.json'
    if resource_path.exists():
        host = json.loads(resource_path.read_text())
        samples = host['samples']
        game_samples = [g for sample in samples for g in sample['gameProcesses']]
        result['hostResources'] = {
            'completedTrace': host['completedTrace'],
            'loaderSha256': host['loaderSha256'],
            'profileRunnerSha256': host['profileRunnerSha256'],
            'pollIntervalSeconds': host['pollIntervalSeconds'],
            'sampleCount': len(samples), 'gameSampleCount': len(game_samples),
            'scopePeakBytes': max((int(s['memory.peak']) for s in samples if 'memory.peak' in s), default=None),
            'sampledGamePeakRssBytes': max((g['rssBytes'] for g in game_samples), default=None),
            'lastObservedGameCpuSeconds': game_samples[-1]['cpuSeconds'] if game_samples else None,
            'lastObservedGameIo': game_samples[-1].get('io') if game_samples else None,
            'caveat': host['caveat'],
        }
args.output.write_text(json.dumps(result, indent=2) + '\n')
print(json.dumps({k: result[k] for k in ['trial', 'modCount', 'timingsMs',
      'sumPrepareAndStartInsideLoadingModsMs', 'loadingModsRegionRemainderMs']}))
