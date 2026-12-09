#!/usr/bin/env python3
"""Create a private, hash-verified runtime or a retargeted source snapshot.

Nothing in the installed loader, game, SDK or runtime is changed. Shared libraries
and mod projects retain their existing frameworks and package references.
"""
import argparse
import hashlib
import json
import pathlib
import shutil
import subprocess
import urllib.request
import zipfile

REPO = pathlib.Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--destination', type=pathlib.Path, required=True)
parser.add_argument('--version', choices=['10.0.16', '11.0.1'], required=True)
parser.add_argument('--action', choices=['runtime', 'source'], required=True)
parser.add_argument('--architecture', choices=['x64', 'x86'], default='x64')
parser.add_argument('--client-profile', action='store_true', help='Add the existing owned-client diagnostic instrumentation.')
parser.add_argument('--loader-profile', action='store_true', help='Measure Initialize entry, readiness and completion only.')
args = parser.parse_args()
destination = args.destination.resolve()
if destination.exists():
    parser.error('Destination must be unused.')
destination.mkdir(parents=True)
(destination / '.reloaded-runtime-comparison-owned').touch()
major = args.version.split('.')[0]
manifest = {'version': args.version, 'architecture': args.architecture,
            'sourceCommit': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=REPO, text=True).strip()}

if args.action == 'runtime':
    metadata_url = f'https://builds.dotnet.microsoft.com/dotnet/release-metadata/{major}.0/releases.json'
    with urllib.request.urlopen(metadata_url, timeout=60) as response:
        metadata_bytes = response.read()
    (destination / 'release-metadata.json').write_bytes(metadata_bytes)
    releases = json.loads(metadata_bytes)['releases']
    release = next(r for r in releases if r['release-version'] == args.version)
    manifest.update(metadataUrl=metadata_url, metadataSha256=hashlib.sha256(metadata_bytes).hexdigest(), files=[])
    for component in ['runtime', 'windowsdesktop']:
        prefix = 'dotnet-runtime-' if component == 'runtime' else 'windowsdesktop-runtime-'
        file = next(f for f in release[component]['files']
                    if f['rid'] == 'win-' + args.architecture and f['name'].startswith(prefix)
                    and f['name'].endswith('.zip'))
        archive = destination / (component + '.zip')
        with urllib.request.urlopen(file['url'], timeout=120) as response, archive.open('wb') as output:
            shutil.copyfileobj(response, output)
        digest = hashlib.sha512(archive.read_bytes()).hexdigest()
        if digest.lower() != file['hash'].lower():
            raise ValueError(f'{component}: SHA512 mismatch')
        with zipfile.ZipFile(archive) as bundle:
            for name in bundle.namelist():
                if not (destination / 'dotnet' / name).resolve().is_relative_to(destination / 'dotnet'):
                    raise ValueError('Archive path escapes private root')
            bundle.extractall(destination / 'dotnet')
        manifest['files'].append({'component': component, 'url': file['url'], 'sha512': digest})
    if not (destination / 'dotnet/dotnet.exe').is_file():
        raise ValueError('Incomplete runtime archive: missing dotnet.exe')
else:
    snapshot = destination / 'source'
    if args.client_profile:
        temporary = destination / 'client-profile'
        subprocess.run(['python', str(REPO / 'tools/performance/prepare-wine-client-profile.py'),
                        '--destination', str(temporary)], check=True)
        shutil.move(temporary / 'source', snapshot)
        shutil.move(temporary / 'instrumentation-manifest.json', destination / 'client-instrumentation.json')
        shutil.rmtree(temporary)
    else:
        shutil.copytree(REPO / 'source', snapshot,
                        ignore=shutil.ignore_patterns('bin', 'obj', 'Output', '.vs', '.git'))
    manifest['projects'] = {}
    for project in ['Reloaded.Mod.Loader', 'Reloaded.Mod.Launcher', 'Reloaded.Mod.Loader.Tests',
                    'Reloaded.Mod.Performance.Windows', 'Reloaded.Mod.Performance.EndToEnd',
                    'Reloaded.Mod.Performance.UiProbe']:
        path = snapshot / project / (project + '.csproj')
        original = path.read_bytes()
        modified = original.replace(b'<TargetFramework>net9.0-windows</TargetFramework>',
                                    f'<TargetFramework>net{major}.0-windows</TargetFramework>'.encode())
        if original == modified:
            raise ValueError(f'{project}: expected one net9 host target')
        modified = modified.replace(b'<RuntimeFrameworkVersion>9.0.8</RuntimeFrameworkVersion>',
                                    f'<RuntimeFrameworkVersion>{args.version}</RuntimeFrameworkVersion>'.encode())
        path.write_bytes(modified)
        manifest['projects'][project] = {'beforeSha256': hashlib.sha256(original).hexdigest(),
                                         'afterSha256': hashlib.sha256(modified).hexdigest()}
    manifest['ownCodeRuntimeAsync'] = False
    manifest['scope'] = 'Host retarget only. Shared libraries, mod TFMs and package versions unchanged.'
    if args.loader_profile:
        path = snapshot / 'Reloaded.Mod.Loader/EntryPoint.cs'
        original = path.read_bytes()
        text = original.decode('utf-8-sig').replace('\r\n', '\n')
        replacements = [
            ('        _reloadedMappedFile = new ReloadedMappedFile(_process.Id);',
             '        LoaderProfile.Begin();\n        using var profileInitialize = LoaderProfile.Measure("Initialize total");\n        _reloadedMappedFile = new ReloadedMappedFile(_process.Id);'),
            ('        CompleteInitialization(setupCompleted: true);',
             '        CompleteInitialization(setupCompleted: true);\n        LoaderProfile.Point("Initialized signal set");'),
            ('        return 0; // Server is no longer part of mod loader, return 0 port.',
             '        LoaderProfile.Point("Initialize work complete");\n        profileInitialize.Dispose();\n        LoaderProfile.Flush();\n        return 0; // Server is no longer part of mod loader, return 0 port.')]
        for old, new in replacements:
            if text.count(old) != 1:
                raise ValueError('Loader instrumentation source shape changed')
            text = text.replace(old, new)
        path.write_text(text)
        shutil.copy2(REPO / 'tools/performance/LoaderProfile.cs', path.with_name('LoaderProfile.cs'))
        manifest['loaderInstrumentation'] = {'originalSha256': hashlib.sha256(original).hexdigest(),
                                            'entrySha256': hashlib.sha256(path.read_bytes()).hexdigest(),
                                            'probeSha256': hashlib.sha256(path.with_name('LoaderProfile.cs').read_bytes()).hexdigest()}
(destination / 'manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
print(json.dumps({'action': args.action, 'destination': str(destination), 'version': args.version}))
