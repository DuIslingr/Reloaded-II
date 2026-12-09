#!/usr/bin/env python3
"""Prepare comparable EntryPoint-only GC diagnostics without editing production source."""
import argparse
import hashlib
import json
import pathlib
import shutil

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--destination', type=pathlib.Path, required=True)
parser.add_argument('--policy', choices=['legacy', 'normal'], required=True)
args = parser.parse_args()
repo = pathlib.Path(__file__).resolve().parents[2]
destination = args.destination.resolve()
if destination.exists():
    parser.error('Destination must be unused.')
destination.mkdir(parents=True)
(destination / '.reloaded-loader-profile-owned').touch()
snapshot = destination / 'source'
shutil.copytree(repo / 'source', snapshot, ignore=shutil.ignore_patterns('bin', 'obj', 'Output', '.vs', '.git'))
entry = snapshot / 'Reloaded.Mod.Loader/EntryPoint.cs'
original = entry.read_bytes()
text = original.decode('utf-8-sig').replace('\r\n', '\n')
begin = '        _reloadedMappedFile = new ReloadedMappedFile(_process.Id);'
signal = '        CompleteInitialization(setupCompleted: true);'
for marker in [begin, signal]:
    if text.count(marker) != 1:
        raise ValueError('Expected exactly one EntryPoint marker: ' + marker)
text = text.replace(begin, '        LoaderProfile.Begin();\n        using var initialize = LoaderProfile.Measure("Initialize total");\n' + begin)
text = text.replace(signal, signal + '\n        LoaderProfile.Point("Initialized signal set");')
start = text.index('        // Force full GC.')
end = text.index('        return 0; // Server is no longer part of mod loader', start)
legacy = text[start:end]
body = ''.join('    ' + line if line.strip() else line for line in legacy.splitlines(True)) if args.policy == 'legacy' else ''
replacement = '        using (LoaderProfile.Measure("Post-signal GC region"))\n        {\n' + body + '        }\n'
replacement += '''        LoaderProfile.Point("Initialize work complete");
        initialize.Dispose();
        LoaderProfile.Flush();
        _ = Task.Run(async () =>
        {
            var elapsed = 0;
            foreach (var delay in new[] { 1, 4, 10, 15 })
            {
                await Task.Delay(TimeSpan.FromSeconds(delay)).ConfigureAwait(false);
                elapsed += delay;
                LoaderProfile.Point($"Post-startup {elapsed}s");
                if (elapsed == 30) LoaderProfile.Point("Observation complete");
                LoaderProfile.Flush();
            }
        });
'''
text = text[:start] + replacement + text[end:]
entry.write_text(text)
probe = repo / 'tools/performance/LoaderProfile.cs'
shutil.copy2(probe, snapshot / 'Reloaded.Mod.Loader/LoaderProfile.cs')
manifest = {'policy': args.policy, 'originalEntrySha256': hashlib.sha256(original).hexdigest(),
            'instrumentedEntrySha256': hashlib.sha256(entry.read_bytes()).hexdigest(),
            'probeSha256': hashlib.sha256(probe.read_bytes()).hexdigest(),
            'observationSeconds': 30,
            'caveats': ['Process-wide approximate managed heap/counters, including game mods and probe work.',
                        'Samples do not force collections. Diagnostic JSON writes occur after measured initialization.']}
(destination / 'instrumentation-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
print(destination)
