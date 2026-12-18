#!/usr/bin/env python3
"""Summarize bounded diagnostic client runs; keep logical HTTP and wire attempts distinct."""
import argparse
import collections
import json
import pathlib

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('run', type=pathlib.Path)
args = parser.parse_args()
rows = [json.loads(line) for line in (args.run / 'client.jsonl').read_text().splitlines()]
resources = [r for r in rows if r['value']['kind'] == 'resource']
starts = [r for r in rows if r['value']['kind'] == 'http-start']
stops = [r for r in rows if r['value']['kind'] == 'http-stop']
wire = [r for r in rows if r['value']['kind'] == 'http-wire' and r['value']['eventId'] == 7]
host = json.loads((args.run / 'host.json').read_text())
if not resources or not host.get('samples'):
    parser.error('Capture has no client resource samples or no scope samples; the run did not complete.')
activities = {r['value']['activity']: r['value'] for r in starts}
wire_hosts = collections.Counter(activities.get(r['value']['activity'], {}).get('host', 'unmapped') for r in wire)
stages = []
for row in rows:
    if row['value']['kind'] not in ['stage', 'download-complete', 'catalog']:
        continue
    nearest = min(resources, key=lambda resource: abs(resource['elapsedMs'] - row['elapsedMs']))
    stages.append({'elapsedMs': row['elapsedMs'], **row['value'], 'sampleDistanceMs': abs(nearest['elapsedMs'] - row['elapsedMs']),
                   'cpuMs': nearest['value']['cpuMs'], 'allocatedBytes': nearest['value']['allocatedBytes'],
                   'workingSetBytes': nearest['value']['workingSetBytes']})
summary = {
    'success': host['exitCode'] == 0 and any(r['value'].get('stage') == 'complete' for r in rows),
    'wallSecondsIncludingProtonStartupAndObservationDelays': host['elapsedSeconds'],
    'clientCpuMsLastSample': resources[-1]['value']['cpuMs'],
    'clientPeakWorkingSetBytesSampled': max(r['value']['workingSetBytes'] for r in resources),
    'clientAllocatedBytesSampledDelta': resources[-1]['value']['allocatedBytes'] - resources[0]['value']['allocatedBytes'],
    'gcCollectionDeltas': [resources[-1]['value']['gc' + str(i)] - resources[0]['value']['gc' + str(i)] for i in range(3)],
    'logicalHttpRequests': len(starts), 'wireHeaderSendAttempts': len(wire),
    'logicalRequestsByHost': dict(collections.Counter(r['value']['host'] for r in starts)),
    'wireAttemptsByOriginalRequestHost': dict(wire_hosts),
    'statuses': dict(collections.Counter(str(r['value']['status']) for r in stops)),
    'redirectEvents': sum(r['value']['kind'] == 'http-redirect' for r in rows),
    'failedEvents': sum(r['value']['kind'] == 'http-failed' for r in rows),
    'peakLogicalConcurrency': max((r['value']['active'] for r in starts), default=0),
    'packages': [r['value'] for r in rows if r['value']['kind'] == 'package'],
    'installed': [r['value'] for r in rows if r['value']['kind'] == 'download-complete'],
    'stages': stages,
    'scopeLastSample': host['samples'][-1],
    'limits': ['Diagnostic overhead is included; observation delays are intentional.',
               'Logical HTTP events include cached operations. Header-send attempts include redirects and are not packet counts.',
               'Client working set differs from the whole Proton scope; Wine reports privateBytes as zero, so it is omitted.',
               'Stage resource attribution uses nearest250ms samples unless an immediate stage sample is present.',
               'IO counters include runtime/cache/file operations and do not represent network bytes.'],
}
print(json.dumps(summary, indent=2))
