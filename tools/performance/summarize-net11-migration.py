#!/usr/bin/env python3
"""Validate migration evidence and write its reviewable results index."""
import hashlib
import json
import pathlib
import re
import statistics
import subprocess
import xml.etree.ElementTree as ET
import zipfile

repo = pathlib.Path(__file__).resolve().parents[2]
raw = repo / 'artifacts/performance/net11-migration'
comparison = repo / 'artifacts/performance/runtime-comparison'
game = repo / 'artifacts/performance/p3r/run-39a0e33926b54c4497339aefbad3ac78'
evidence = {}

def record(path):
    path = pathlib.Path(path)
    evidence[str(path.relative_to(repo))] = hashlib.sha256(path.read_bytes()).hexdigest()
    return path

def read(path):
    return json.loads(record(path).read_text())

def tests(path, passed, skipped=0):
    counts = ET.parse(record(path)).find('.//{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}Counters').attrib
    assert int(counts['failed']) == 0 and int(counts['passed']) == passed, counts
    assert int(counts['total']) - int(counts['executed']) == skipped, counts
    return {'passed': passed, 'skipped': skipped}

result = {'date': '2026-12-09', 'productionSourceCommit': 'a2693d0e620707c92899225bfc83470c9d283fb4',
          'framework': 'net11.0', 'applicationMinimumRuntime': '11.0.1',
          'libraryPolicy': 'Reuse existing assets; no additional net11 library variants. IO retains its two established API contracts.',
          'validation': {}, 'macro': {}, 'wine': {}, 'game': {}}
validation = result['validation']
ci = read(raw / 'final-ci-status.json')
assert ci['conclusion'] == 'success' and ci['headSha'] == result['productionSourceCommit']
log = record(raw / 'windows-ci-final.log').read_text()
assert '##[error]' not in log
assert re.search(r'Passed!\s+- Failed:\s+0, Passed:\s+334, Skipped:\s+4, Total:\s+338', log)
validation['windowsCI'] = {**ci, 'passed': 334, 'skipped': 4}
validation['nativeX86'] = tests(raw / 'native-x86-final/loader.trx', 81)
validation['nativeIO'] = tests(raw / 'native-io-final/io.trx', 99)
validation['nativeInstaller'] = tests(raw / 'native-installer/windows-tests.trx', 44)
validation['linuxInstaller'] = tests(raw / 'installer-results/installer.trx', 44)
validation['linuxIO'] = {target: tests(raw / f'io-results/final-{target}.trx', 91, 4) for target in ['net5.0', 'net7.0']}
index_log = record(raw / 'index-tests.log').read_bytes()
assert re.search(rb'Passed!\s+- Failed:\s+0, Passed:\s+4, Skipped:\s+0', index_log)
validation['indexBuilder'] = {'passed': 4, 'logSha256': hashlib.sha256(index_log).hexdigest()}
urls = read(raw / 'runtime-url-checks.json')
assert len(urls) == 4 and all(row.get('status') == 200 for row in urls)
validation['runtimeUrls'] = urls
validation['runtimeDependencyProbe'] = read(raw / 'native-runtime-probe/dependencies.json')

# The workload every macrobenchmark file must cover (run.py defaults: sizes and per-profile cases).
profile_cases = {
    'clean': ['discovery', 'double-discovery', 'dependencies', 'sort', 'app-list', 'refresh', 'services', 'runtime-enumeration'],
    'metadata': ['discovery', 'refresh'],
    'malformed': ['discovery', 'double-discovery'],
    'large': ['discovery', 'services', 'runtime-enumeration'],
}
expected_cases = {(size, profile, case) for size in [50, 200, 500] for profile, names in profile_cases.items() for case in names}
for name, filename in [('before', 'macro-before.json'), ('after', 'macro-final.json')]:
    data = read(raw / filename)
    assert len(data['rows']) == 45 and data['samplesPerCase'] == 5
    assert {(row['mods'], row['profile'], row['case']) for row in data['rows']} == expected_cases, 'Macro workload differs from the expected cases'
    assert all(len(row['samples']) == 5 for row in data['rows'])
    result['macro'][name] = {'runtime': data['rows'][0]['samples'][0]['runtime'], 'samplesPerCase': 5,
                            'candidateSource': 'a3d5fa4e' if name == 'before' else result['productionSourceCommit'],
                            'rows': [{key: row[key] for key in ['mods', 'profile', 'case', 'medianMs', 'minMs', 'maxMs', 'medianAllocatedBytes']} for row in data['rows']]}

manifest = read(raw / 'wine-comparison-final.json')
assert manifest['completed']
signatures = set()
for variant in ['before', 'after']:
    samples = []
    for row in manifest['rows']:
        if row['warmup'] or row['variant'] != variant:
            continue
        events = [json.loads(line) for line in record(comparison / row['layout'] / 'client.jsonl').read_text().splitlines()]
        stage = next(event for event in events if event['value'].get('stage') == 'startup-base-page-rendered')
        resource = next(event['value'] for event in reversed(events[:events.index(stage)]) if event['value'].get('kind') == 'resource')
        preview = read(comparison / row['preview'] / 'preview.json')
        assert len(preview['rows']) == 47
        signatures.add(tuple(sorted((item['config'], item['id'], item['files'], item['ignored'], item['ignoredSetSha256']) for item in preview['rows'])))
        http = [event for event in events if 'http' in event['value'].get('kind', '').lower()]
        assert not http
        samples.append({'pathPresenceMs': stage['elapsedMs'], 'startupAllocatedBytes': resource['allocatedBytes'],
                        'previewMs': preview['totalElapsedMs'], 'previewAllocatedBytes': preview['totalAllocatedBytes'], 'httpEvents': len(http)})
    assert len(samples) == 5
    result['wine'][variant] = {key: {'median': statistics.median(item[key] for item in samples),
                                   'min': min(item[key] for item in samples), 'max': max(item[key] for item in samples)} for key in samples[0]}
assert len(signatures) == 1
result['wine']['identicalPreviewSets'] = True
result['wine']['catalogConfigs'] = 53
result['wine']['previewConfigs'] = 47
result['wine']['previewFiles'] = sum(item[2] for item in next(iter(signatures)))
result['wine']['ignoredFiles'] = sum(item[3] for item in next(iter(signatures)))

attempts = []
for name in ['net11-migration-original-mods', 'net11-migration-menu', 'net11-migration-menu-input',
             'net11-migration-menu-confirm', 'net11-migration-user-menu', 'net11-migration-window-proof', 'net11-migration-final']:
    host = read(game / name / 'host-resources.json')
    trace = read(game / name / 'loader-profile.json')
    assert trace['runtime'] == '.NET 11.0.1'
    images = trace['nativeAssemblerImages']
    assert any(module['module'].upper().startswith('FASM') for module in images), 'FASM image missing from the trace'
    # The whole image, not just its base, must stay below 4 GiB.
    assert all(int(module['baseAddress'], 16) + int(module['imageBytes']) <= 2**32 for module in images)
    attempts.append({'trial': name, 'finalLibraryPolicy': name == 'net11-migration-final',
                     'observationPassed': host['completedTrace'], 'observationSeconds': host['postInitializationObservationSeconds'],
                     'loaderSha256': host['loaderSha256'], 'nativeAssemblerImages': trace['nativeAssemblerImages']})
assert attempts[-1]['observationPassed'] and attempts[-1]['observationSeconds'] == 120
result['game'] = {'attempts': attempts, 'originalModFiles': read(raw / 'game-setup.json'),
                  'preliminaryCrash': read(raw / 'game-crash-summary.json'),
                  'windowVerification': read(raw / 'menu-window-verification.json'),
                  'finalWindow': read(raw / 'final-game-window.json'),
                  'finalScreenshot': read(raw / 'final-menu-capture.json')}
record(repo / result['game']['finalScreenshot']['path'])

archive = record(raw / 'ci-final-loader/Release.zip')
with zipfile.ZipFile(archive) as bundle:
    names = bundle.namelist()
    assert not any(name.endswith('System.Private.CoreLib.dll') for name in names)
    assert not any(re.search(r'(^|/)net(?:5|7|9)\.0(/|$)', name, re.I) for name in names)
    configs = {name: json.loads(bundle.read(name))['runtimeOptions'] for name in names if name.endswith('.runtimeconfig.json')}
    assert len(configs) == 3
    assert all(all(item['version'] == '11.0.1' for item in cfg['frameworks']) for cfg in configs.values())
    result['package'] = {'releaseBytes': archive.stat().st_size, 'oldTargetDirectories': False,
                         'bundledCoreRuntime': False, 'runtimeConfigs': configs}
for filename in ['Installer/Setup.exe', 'Installer-Static/Setup-Linux.exe']:
    record(raw / 'ci-final-installer' / filename)
validation['backupIntegrity'] = read(raw / 'original-backup-integrity.json')
assert validation['backupIntegrity']['unchanged']
validation['cleanup'] = read(raw / 'cleanup.json')
assert validation['cleanup']['ownedPrefixesIdle'] and validation['cleanup']['baselineAssemblerRestored']
result['evidenceSha256'] = evidence
destination = repo / 'tools/performance/baseline-net11-migration.json'
destination.write_text(json.dumps(result, indent=2) + '\n')
print(destination)
