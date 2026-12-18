#!/usr/bin/env python3
"""Validate the fixed-library regression matrix and matched real-game captures."""
import argparse
import hashlib
import json
import pathlib
import statistics
import xml.etree.ElementTree as ET

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--game-root', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
args = parser.parse_args()
base, game = args.root.resolve(), args.game_root.resolve()
if not (base / '.reloaded-runtime-hook-fix-owned').is_file() or not (game / '.reloaded-p3r-owned').is_file():
    parser.error('Owned experiment and game required.')
evidence = {}

def read(relative):
    path = base / relative
    evidence[relative] = hashlib.sha256(path.read_bytes()).hexdigest()
    return json.loads(path.read_text(encoding='utf-8-sig'))

def native(folder, expected):
    data = read(folder + '/results.json')
    if not data['success'] or not data['profileAbsentAfter'] or not data['localCacheAbsentAfter']:
        raise ValueError('Native test/cleanup failed: ' + folder)
    tests = set()
    for path in (base / folder).glob('*.trx'):
        evidence[str(path.relative_to(base))] = hashlib.sha256(path.read_bytes()).hexdigest()
        tests.update((r.attrib['testName'], r.attrib['outcome']) for r in ET.parse(path).findall('.//{*}UnitTestResult'))
    passed = sum(outcome == 'Passed' for _, outcome in tests)
    skipped = sum(outcome == 'NotExecuted' for _, outcome in tests)
    if passed != expected or any(outcome not in ['Passed', 'NotExecuted'] for _, outcome in tests):
        raise ValueError('Wrong coverage: ' + folder)
    return {'passed': passed, 'skipped': skipped}

def wine(folder, version):
    path = base / folder / 'tests.jsonl'
    evidence[str(path.relative_to(base))] = hashlib.sha256(path.read_bytes()).hexdigest()
    rows = [json.loads(line) for line in path.read_text().splitlines()]
    if len(rows) != 7 or not all(r['passed'] and r['runtime'] == version for r in rows):
        raise ValueError('Wine library tests failed: ' + folder)
    return {'passed': len(rows), 'runtime': version}

summary = {'schema': 1, 'sourceCommit': '04e6856a1db055c6c9a1e56ce2676e2778acd443',
           'fix': 'Load native FASM before allocating its constrained text/result buffers.',
           'sdk': '11.0.100', 'nativeWindows': {}, 'wine': {}, 'p3r': {},
           'libraryCommits': {'upstreamVersion': '4b6231d', 'existingModBackport': 'b16701c'},
           'libraryFork': 'https://github.com/DuIslingr/Reloaded.Assembler',
           'productionRuntimeMigrationApplied': False}
for version in ['10', '11']:
    summary['nativeWindows']['net' + version] = {
        'loaderRegression': native('native-loader' + version, 230),
        'backportX64': native('native-assembler' + version + '-x64', 7),
        'backportX86': native('native-backport' + version + '-x86-validated', 7),
        'upstreamVersionX64': native('native-upstream' + version + '-x64-validated', 7)}
    runtime = '.NET 10.0.16' if version == '10' else '.NET 11.0.1'
    summary['wine']['net' + version] = {
        'backport': wine('wine-assembler-tests' + version, runtime),
        'upstreamVersion': wine('wine-upstream-validated' + version, runtime)}
    trial = game / ('hookfix' + version + '-stability-60')
    host = json.loads((trial / 'host-resources.json').read_text())
    trace = json.loads((trial / 'loader-profile.json').read_text())
    if not host['completedTrace'] or host['postInitializationObservationSeconds'] != 60 or trace['runtime'] != runtime:
        raise ValueError('Game stability check failed')
    summary['p3r']['net' + version] = {'runtime': runtime, 'initializationCompleted': True,
        'postInitializationAliveSeconds': 60, 'nativeAssemblerImages': trace['nativeAssemblerImages']}
    for name in ['loader-profile.json', 'host-resources.json']:
        path = trial / name
        evidence['p3r/' + trial.name + '/' + name] = hashlib.sha256(path.read_bytes()).hexdigest()
extra = game / 'hookfix10-menu-observation/host-resources.json'
extra_host = json.loads(extra.read_text())
if not extra_host['completedTrace'] or extra_host['postInitializationObservationSeconds'] != 120:
    raise ValueError('Additional menu observation failed or was not 120 seconds')
summary['p3r']['net10']['additionalObservationSeconds'] = extra_host['postInitializationObservationSeconds']
summary['p3r']['net10']['menuEvidence'] = 'Owned-window screenshot, menu10-screen.png; visually inspected.'
summary['p3r']['net11']['menuEvidence'] = 'User confirmed the main menu during this experiment.'
control = game / 'hookfix11-unchanged-rebuild/host-resources.json'
if json.loads(control.read_text())['completedTrace']:
    raise ValueError('Unchanged-source causal control unexpectedly passed')
summary['causalControl'] = 'Unchanged rebuild of the same old library source fails net11; four-line reordered build succeeds. Compiler, TFM, dependencies and original native bytes matched.'
summary['backwardCompatibility'] = json.loads((game / 'hookfix9-backward-control/loader-profile.json').read_text())['runtime']
if summary['backwardCompatibility'] != '.NET 9.0.23':
    raise ValueError('Unexpected .NET9 control')
matched = read('p3r-matched.json')
if not matched['completed'] or len(matched['rows']) != 12:
    raise ValueError('Incomplete real-game timing matrix')
for version in ['10', '11']:
    rows = [r for r in matched['rows'] if r['runtime'].startswith('.NET ' + version + '.') and not r['warmup']]
    if len(rows) != 5:
        raise ValueError('Expected five measured processes per runtime')
    summary['p3r']['net' + version]['startup'] = {
        key: {'median': statistics.median(r[key] for r in rows), 'min': min(r[key] for r in rows), 'max': max(r[key] for r in rows)}
        for key in ['elapsedMs', 'allocatedBytes', 'gen0', 'gen1', 'gen2']}
summary['p3r']['method'] = matched['method'] + ' Clock begins at managed Initialize, after bootstrapper/CoreCLR startup; allocation and GC counters are process-wide. No gameplay FPS measurement.'
native_path = game / 'reloaded/Mods/reloaded.sharedlib.hooks/x64/FASMX64.DLL'
summary['nativeFasmSha256'] = hashlib.sha256(native_path.read_bytes()).hexdigest()
if summary['nativeFasmSha256'] != matched['nativeFasmSha256']:
    raise ValueError('Native DLL changed')
summary['fixedManagedAssemblerSha256'] = matched['fixedAssemblerSha256']
summary['cleanup'] = read('cleanup.json')
if not summary['cleanup']['ownedPrefixesIdle'] or not summary['cleanup']['gameLoaderSettingRestored']:
    raise ValueError('Owned test cleanup incomplete')
summary['originalBackup'] = read('original-backup-integrity.json')
if not summary['originalBackup']['unchanged']:
    raise ValueError('Original backup changed')
summary['evidenceSha256'] = evidence
args.output.write_text(json.dumps(summary, indent=2) + '\n')
print(args.output)
