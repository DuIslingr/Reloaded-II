#!/usr/bin/env python3
"""Measure real bulk config persistence in fresh processes; build the host first."""
import argparse
import hashlib
import json
import pathlib
import statistics
import subprocess
import tempfile

repo = pathlib.Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dll', type=pathlib.Path, default=repo / 'source/Reloaded.Mod.Performance/bin/x64/Release/net10.0/Reloaded.Mod.Performance.dll')
parser.add_argument('--output', type=pathlib.Path, required=True)
args = parser.parse_args()
rows = []
def run(*arguments):
    return json.loads(subprocess.check_output(['dotnet', str(args.dll.resolve()), *map(str, arguments)], text=True, timeout=30))

with tempfile.TemporaryDirectory(prefix='reloaded-config-write-') as folder:
    for count in [50, 200, 500]:
        root = pathlib.Path(folder) / str(count)
        run('generate', root, count, 'metadata')
        run('measure', root, 'config-write')  # Discarded fresh process; warms files, not the measured process JIT.
        samples = [run('measure', root, 'config-write') for _ in range(5)]
        assert all(s['resultCount'] == count + 2 for s in samples)
        rows.append({'mods': count, 'medianMs': statistics.median(s['elapsedMs'] for s in samples),
                     'medianAllocatedBytes': statistics.median(s['allocatedBytes'] for s in samples), 'samples': samples})
result = {'method': 'Fresh process per sample; five samples per size; filesystem warm. Actual ModConfig/AppConfig/LoaderConfig atomic writes after discovery. Includes write JIT/metadata, excludes discovery, process launch and fixture generation. No forced GC.',
          'hostSha256': hashlib.sha256(args.dll.read_bytes()).hexdigest(),
          'ioSha256': hashlib.sha256((args.dll.parent / 'Reloaded.Mod.Loader.IO.dll').read_bytes()).hexdigest(), 'rows': rows}
args.output.parent.mkdir(parents=True, exist_ok=True)
args.output.write_text(json.dumps(result, indent=2) + '\n')
for row in rows:
    print(row['mods'], row['medianMs'], row['medianAllocatedBytes'], flush=True)
