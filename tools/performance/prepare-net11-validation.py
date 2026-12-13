#!/usr/bin/env python3
"""Bundle current migration tests with a private runtime; never install runtimes."""
import argparse
import hashlib
import json
import pathlib
import shutil
import subprocess
import zipfile

repo = pathlib.Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--kind', choices=['loader', 'io', 'installer'], required=True)
parser.add_argument('--tests', type=pathlib.Path, required=True)
parser.add_argument('--destination', type=pathlib.Path, required=True)
parser.add_argument('--architecture', choices=['x64', 'x86'], default='x64')
parser.add_argument('--runtime', type=pathlib.Path)
parser.add_argument('--worker', type=pathlib.Path)
args = parser.parse_args()
out = args.destination.resolve()
if out.exists():
    parser.error('Destination must be unused; preserve earlier results.')
runtime = args.runtime or repo / f'artifacts/performance/runtime-comparison/private11-{args.architecture}/dotnet'
assembly = {'loader': 'Reloaded.Mod.Loader.Tests.dll', 'io': 'Reloaded.Mod.Loader.IO.Tests.dll',
            'installer': 'Reloaded.Mod.Installer.DependencyInstaller.Tests.dll'}[args.kind]
if not (args.tests / assembly).is_file() or not (runtime / 'shared/Microsoft.NETCore.App/11.0.1').is_dir():
    parser.error('Built tests and a private .NET 11.0.1 runtime are required.')
trees = {'tests': args.tests, 'dotnet': runtime,
         'test-platform': repo / 'artifacts/performance/windows-remaining/test-platform',
         'app-local-vc': repo / 'artifacts/performance/windows-remaining/app-local-vc'}
if args.kind == 'loader':
    for name in ['TestModA', 'TestModB', 'TestModC', 'TestModD', 'TestModE']:
        fixture = args.tests / 'Mods' / name
        if not (fixture / 'ModConfig.json').is_file():
            # The legacy fixture projects only set OutputPath for AnyCPU.
            # Architecture-specific builds keep their normal bin/<arch> output.
            fixture = args.tests.resolve().parent.parent / 'Testing/Mods' / name / 'bin' / args.architecture / 'Release'
            if not (fixture / 'ModConfig.json').is_file():
                parser.error(f'Missing built loader fixture: {name}')
            trees['tests/Mods/' + name] = fixture
        if json.loads((fixture / 'ModConfig.json').read_text(encoding='utf-8-sig'))['ModId'] != name:
            parser.error(f'Unexpected loader fixture: {name}')
if args.kind == 'installer':
    if args.architecture != 'x64' or not args.worker or not (args.worker / 'Installer.dll').is_file():
        parser.error('Installer tests require an x64 host and the harmless worker directory.')
    trees['worker'] = args.worker
for tree in trees.values():
    if not tree.is_dir():
        parser.error(f'Missing prepared tools: {tree}')
    # The archive would otherwise be picked up by the traversal while it is being written.
    if out == tree.resolve() or out.is_relative_to(tree.resolve()):
        parser.error(f'Destination must not be inside an input tree: {tree}')
out.mkdir(parents=True)
stem = 'installer-tests' if args.kind == 'installer' else 'unit'
archive = out / (stem + '.zip')
with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED, compresslevel=1) as bundle:
    for label, tree in trees.items():
        for path in sorted(tree.rglob('*')):
            if path.is_file():
                bundle.write(path, pathlib.PurePosixPath(label) / path.relative_to(tree))
manifest = {'sha256': hashlib.sha256(archive.read_bytes()).hexdigest(),
            'testAssemblySha256': hashlib.sha256((args.tests / assembly).read_bytes()).hexdigest(),
            'sourceCommit': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=repo, text=True).strip(),
            'runtime': '11.0.1', 'architecture': args.architecture, 'kind': args.kind}
(out / (stem + '-manifest.json')).write_text(json.dumps(manifest, indent=2) + '\n')
options = {'completion': 'results.json', 'framework': '11.0', 'platform': args.architecture, 'assembly': assembly}
if args.kind == 'io':
    options['groups'] = {'io': 'FullyQualifiedName~Reloaded.Mod.Loader.IO.Tests'}
elif args.kind == 'loader':
    options['groups'] = {'loader': 'FullyQualifiedName~Reloaded.Mod.Loader.Tests.Loader.|FullyQualifiedName~Reloaded.Mod.Loader.Tests.IO.|FullyQualifiedName~NativeModConfigTests|FullyQualifiedName~LoaderReadinessTests|FullyQualifiedName~Reloaded.Mod.Loader.Tests.Update.UpdaterTests'}
(out / (stem + '-options.json')).write_text(json.dumps(options, indent=2) + '\n')
script = 'run-windows-runtime-install.ps1' if args.kind == 'installer' else 'run-windows-unit.ps1'
shutil.copy2(repo / 'tools/performance' / script, out / script)
print(json.dumps({'destination': str(out), 'bundleBytes': archive.stat().st_size, **manifest}))
