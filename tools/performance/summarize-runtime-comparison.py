#!/usr/bin/env python3
"""Validate the completed comparison and emit a path-sanitized evidence summary."""
import argparse
import hashlib
import json
import pathlib
import statistics
import xml.etree.ElementTree as ET

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
parser.add_argument('--game-root', type=pathlib.Path, required=True)
args = parser.parse_args()
base = args.root.resolve()
if not (base / '.reloaded-runtime-comparison-owned').is_file():
    parser.error('Owned comparison required.')
game = args.game_root.resolve()
if not (game / '.reloaded-p3r-owned').is_file():
    parser.error('Owned P3R copy required.')
evidence = {}

def read(relative):
    path = base / relative
    evidence[relative] = hashlib.sha256(path.read_bytes()).hexdigest()
    return json.loads(path.read_text(encoding='utf-8-sig'))

def stats(rows):
    return {key: {'median': statistics.median(row[key] for row in rows),
                  'min': min(row[key] for row in rows), 'max': max(row[key] for row in rows)} for key in rows[0]}

def signature(rows):
    return [(r['id'], r['files'], r['ignored'], r['ignoredSetSha256']) for r in rows]

result = {'schema': 1, 'sourceCommit': '0e287aaa0a8f487ce146190982ae6d2746356c56',
          'sdk': '11.0.100', 'versions': {'net10': '10.0.16', 'net11': '11.0.1'},
          'scope': 'Retargeted hosts and matching runtimes; shared library/mod TFMs and package versions unchanged; own-code Runtime Async not enabled.',
          'nativeWindows': {}, 'wine': {}, 'p3r': {}, 'selectedRuntime': None,
          'decision': 'Hold migration: both candidates fail actual P3R/Femc startup. Isolated probes and UI/unit success do not waive that gate.',
          'productionMigrationApplied': False}
result['nativeWindows']['environment'] = read('inventory.json')
result['runtimeManifests'] = {name: read(name + '/manifest.json') for name in
                            ['private10-x64', 'private11-x64', 'private10-x86-correct', 'private11-x86']}
result['candidateManifests'] = {name: read(name + '/manifest.json') for name in ['net10', 'net11', 'client10', 'client11']}
for version in ['10', '11']:
    prefix = 'native' + version + '/'
    names = set()
    for filename in ['results.json', 'remaining-results.json']:
        data = read(prefix + filename)
        if not data['success'] or not data['profileAbsentAfter'] or not data['localCacheAbsentAfter']:
            raise ValueError('Native regression or cleanup failed')
    # Every expected test group must be present, not just whichever TRX files exist.
    trx_files = ['loader', 'ui', 'startup', 'requests', 'steam-trash', 'remaining']
    for name in trx_files:
        if not (base / ('native' + version) / (name + '.trx')).is_file():
            raise ValueError('Missing native test results: ' + name + '.trx')
    for path in (base / ('native' + version)).glob('*.trx'):
        evidence[str(path.relative_to(base))] = hashlib.sha256(path.read_bytes()).hexdigest()
        names.update((r.attrib['testName'], r.attrib['outcome']) for r in ET.parse(path).findall('.//{*}UnitTestResult'))
    if not names or any(outcome not in ['Passed', 'NotExecuted'] for _, outcome in names):
        raise ValueError('Missing/failed test coverage')
    if sum(outcome == 'Passed' for _, outcome in names) != 230 or sum(outcome == 'NotExecuted' for _, outcome in names) != 4:
        raise ValueError('Unexpected native test counts')
    ui = read('native-client' + version + '/layout-results.json')
    if not ui['success'] or ui['modConfigCount'] != 47 or not ui['profileAbsentAfter'] or not ui['localCacheAbsentAfter']:
        raise ValueError('Native rendered-client check or cleanup failed')
    result['nativeWindows']['net' + version] = {
        'passed': sum(outcome == 'Passed' for _, outcome in names),
        'skipped': sum(outcome == 'NotExecuted' for _, outcome in names),
        'renderedClient': {'passed': True, 'fixtureModConfigs': ui['modConfigCount'], 'layout': ui['layout']}}

native = read('native-preview/preview-results.json')
if not native['success'] or len(native['rows']) != 10:
    raise ValueError('Incomplete native preview comparison')
if [r['variant'] for r in native['rows']].count('before') != 5 or [r['variant'] for r in native['rows']].count('after') != 5:
    raise ValueError('Native preview needs five rows per variant')
reference = signature(native['rows'][0]['data']['rows'])
if len(reference) != 47 or not all(signature(r['data']['rows']) == reference for r in native['rows']):
    raise ValueError('Native preview output parity failed')
result['fixture'] = {'modConfigs': 47, 'uniqueModIds': len(set(r[0] for r in reference)),
                     'payloadFiles': sum(r[1] for r in reference), 'exactPreviewParityAcrossRuntimesAndOperatingSystems': True}
result['nativeWindows']['previewMethod'] = 'UNC redirected-drive fixture; fresh processes in balanced order. First pair excluded as warmups; four measured samples per runtime. Not local-SSD storage performance.'
for version, variant in [('10', 'before'), ('11', 'after')]:
    rows = [r['data'] for r in native['rows'] if r['variant'] == variant][1:]
    result['nativeWindows']['net' + version]['preview'] = stats([
        {'helperMs': sum(x['elapsedMs'] for x in r['rows']), 'totalMs': r['totalElapsedMs'],
         'cpuMs': r['totalCpuMs'], 'allocatedBytes': r['totalAllocatedBytes'],
         'workingSetBytes': r['workingSetBytes']} for r in rows])

wine = read('wine-comparison-matched.json')
if not wine['completed'] or len(wine['rows']) != 12:
    raise ValueError('Incomplete Wine comparison')
http_events = 0
for version in ['10', '11']:
    rows = []
    for row in wine['rows']:
        if row['variant'] != version or row['warmup']:
            continue
        preview = read(row['preview'] + '/preview.json')
        if signature(preview['rows']) != reference:
            raise ValueError('Cross-runtime/OS preview output parity failed')
        path = base / row['layout'] / 'client.jsonl'
        evidence[str(path.relative_to(base))] = hashlib.sha256(path.read_bytes()).hexdigest()
        events = [json.loads(line) for line in path.read_text().splitlines()]
        http_events += sum(e['value'].get('kind', '').startswith('http') for e in events)
        index = next(i for i, e in enumerate(events) if e['value'].get('stage') == 'startup-base-page-rendered')
        # Only samples taken before the startup marker count; never wrap around to the last event.
        earlier = [e['value'] for e in events[:index] if e['value'].get('kind') == 'resource']
        if index == 0 or not earlier or events[index - 1]['value'].get('kind') != 'resource':
            raise ValueError('Missing immediate startup resource sample')
        resource = earlier[-1]
        layout = read(row['layout'] + '/layout.json')
        host = read(row['layout'] + '/host.json')
        if host['exitCode'] != 0 or layout['dpiX'] != 96:
            raise ValueError('Wine rendered-client check failed')
        rows.append({'basePagePresentMs': events[index]['elapsedMs'], 'clientCpuMs': resource['cpuMs'],
                     'clientAllocatedBytes': resource['allocatedBytes'], 'clientWorkingSetBytes': resource['workingSetBytes'],
                     'previewHelperMs': sum(x['elapsedMs'] for x in preview['rows']),
                     'previewTotalMs': preview['totalElapsedMs'], 'previewCpuMs': preview['totalCpuMs'],
                     'previewAllocatedBytes': preview['totalAllocatedBytes']})
    if len(rows) != 5:
        raise ValueError('Expected five measured Wine samples per runtime')
    result['wine']['net' + version] = stats(rows)
result['wine']['method'] = 'Five balanced fresh processes per runtime after one warmup each. Local owned data, warm filesystem. Clock starts in App construction; historical stage name means BasePage presence, not first paint or full animation completion. Layout screenshots verify rendering separately. Diagnostic setup omits dependency installation, update checks and bootstrapper sanity writes.'
result['wine']['observedHttpEventsDuringMeasuredLayoutRuns'] = http_events

interop = read('native-interop/interop-results.json')
if not interop['success'] or len(interop['rows']) != 5 or not interop['scratchAbsentAfter']:
    raise ValueError('Native interop matrix or cleanup failed')
result['nativeWindows']['interop'] = [{'variant': r['variant'], 'exitCode': r['exitCode'],
                                       'stages': [e['stage'] for e in r['events']]} for r in interop['rows']]
for version in ['9', '10', '11']:
    for prefix in ['assembler', 'exit-hook', 'threadpool-hook']:
        label = prefix + version + '-wine' + ('-final' if prefix == 'assembler' else '')
        row = read(label + '/result.json')
        path = base / label / 'probe.jsonl'
        evidence[str(path.relative_to(base))] = hashlib.sha256(path.read_bytes()).hexdigest()
        events = [json.loads(line) for line in path.read_text().splitlines()]
        required_stage = 'passed' if prefix == 'assembler' else 'exit-hook-passed'
        if row['exitCode'] != 0 or not any(e['stage'] == required_stage for e in events):
            raise ValueError('Wine interop check failed')
        # Each probe must have run on the expected runtime and architecture, and on the intended thread.
        if not all(e['runtime'].startswith('.NET ' + version + '.') and e['architecture'] == 'X64' for e in events):
            raise ValueError('Wine probe ran on an unexpected runtime or architecture')
        if prefix != 'assembler':
            hook = [e for e in events if e['stage'] == 'before-exit-hook']
            if len(hook) != 1 or hook[0]['data']['threadpool'] != (prefix == 'threadpool-hook'):
                raise ValueError('Wine exit-hook probe ran on the wrong thread')
result['wine']['interop'] = 'Unchanged existing assembler; own-child process-exit hook on entry thread and thread pool pass on .NET 9.0.23/10.0.16/11.0.1.'
result['p3r'] = {
    'fixture': 'Owned P3R/Femc 2.7 + PR448, 22-mod dependency closure; existing mod binaries unchanged.',
    'net9_0_10': 'Initialize completes; diagnostic control only.',
    'net9_0_23': 'Initialize completes; diagnostic control only.',
    'net10_0_16': 'Early fatal exit at Reloaded.Assembler.Assemble from ProcessExitHook/SetupHooks; shipping R2R and untrimmed IL controls both fail.',
    'net11_0_1': 'Early fatal exit at the same assembler/process-exit-hook path; runtime confirmed by Wine event log.',
    'startupPerformance': None,
    'limits': 'No valid new-runtime initialization, menu, gameplay or FPS comparison. WinBoat has a VirtIO display-only adapter and no gaming GPU; native Windows P3R/Femc was not run.'}
for trial, runtime in [('runtime9-current-control', '.NET 9.0.10'), ('runtime9-latest-control', '.NET 9.0.23')]:
    path = game / trial / 'loader-profile.json'
    evidence['p3r/' + trial + '/loader-profile.json'] = hashlib.sha256(path.read_bytes()).hexdigest()
    trace = json.loads(path.read_text())
    if trace['runtime'] != runtime or not any(e['name'] == 'Initialize work complete' for e in trace['events']):
        raise ValueError('P3R control failed')
for trial, runtime in [('runtime10-il-control', '10.0.16'), ('runtime11-seh-confirm', '11.0.1')]:
    path = game / (trial + '-driver.log')
    evidence['p3r/' + path.name] = hashlib.sha256(path.read_bytes()).hexdigest()
    text = path.read_text(errors='replace')
    if not all(marker in text for marker in ['.NET Version: ' + runtime, 'Reloaded.Assembler.Assembler.Assemble', 'ProcessExitHook', 'Unhandled exception code c0000005']):
        raise ValueError('Expected P3R crash signature missing')
    resources = json.loads((game / trial / 'host-resources.json').read_text())
    if resources['completedTrace'] or (game / trial / 'loader-profile.json').exists():
        raise ValueError('P3R failure status changed; update the decision record')
result['originalBackup'] = read('original-backup-integrity.json')
if not result['originalBackup']['unchanged']:
    raise ValueError('Original backup changed')
result['cleanup'] = read('final-prefix-audit.json')
if not result['cleanup']['idle'] or not result['cleanup']['gameLoaderSettingRestored']:
    raise ValueError('Owned prefix or loader setting was not restored')
result['wine']['clientFixtureModConfigs'] = len(list((base / 'wine-client/installation/Mods').rglob('ModConfig.json')))
result['evidenceSha256'] = evidence
args.output.write_text(json.dumps(result, indent=2) + '\n')
print(args.output)
