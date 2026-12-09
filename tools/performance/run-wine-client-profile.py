#!/usr/bin/env python3
"""Launch one owned diagnostic client; record its cgroup and stop only that scope."""
import argparse
import json
import os
import pathlib
import re
import subprocess
import time
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
parser.add_argument('--larger-sample', action='store_true', help='One new package per game, largest below8MB, instead of two smallest.')
parser.add_argument('--preview-only', action='store_true', help='Browse/render previews without installing additional packages.')
parser.add_argument('--layout-only', action='store_true', help='Capture the rendered settings window and exit without browsing packages.')
args = parser.parse_args()
root, output = args.root.resolve(), args.output.resolve()
if not (root / '.reloaded-client-stress-owned').is_file() or output.exists():
    parser.error('An owned root and unused output directory are required.')
output.mkdir(parents=True)
installation, compat = root / 'installation', root / 'compat'
for proc in pathlib.Path('/proc').glob('[0-9]*'):
    try:
        if os.fsencode('STEAM_COMPAT_DATA_PATH=' + str(compat)) in (proc / 'environ').read_bytes().split(b'\0'):
            raise RuntimeError('Owned prefix is already in use.')
    except OSError:
        pass
steam = pathlib.Path.home() / '.local/share/Steam'
proton = steam / 'compatibilitytools.d/Proton-CachyOS Latest/proton'
runtime = steam / 'steamapps/common/SteamLinuxRuntime_4/run'
env = os.environ.copy()
env.update({'STEAM_COMPAT_DATA_PATH': str(compat), 'STEAM_COMPAT_CLIENT_INSTALL_PATH': str(steam),
            'STEAM_COMPAT_INSTALL_PATH': str(installation), 'STEAM_COMPAT_APP_ID': '2161700',
            'SteamAppId': '2161700', 'SteamGameId': '2161700', 'PROTON_LOG': '0',
            'DOTNET_ROOT': r'C:\Program Files\dotnet', 'DOTNET_ROOT_X64': r'C:\Program Files\dotnet',
            'WINEDLLOVERRIDES': 'dsound=b',
            # Diagnostic process only: hash query text immediately in our listener; never persist it.
            'DOTNET_SYSTEM_NET_HTTP_DISABLEURIREDACTION': '1',
            'RELOADED_CLIENT_PROFILE': 'Z:' + str(output / 'client.jsonl').replace('/', '\\')})
for key in ['COREHOST_TRACE', 'COREHOST_TRACEFILE', 'DOTNET_STARTUP_HOOKS']:
    env.pop(key, None)
env['RELOADED_PROFILE_LARGER_SAMPLE'] = '1' if args.larger_sample else '0'
env['RELOADED_PROFILE_PREVIEW_ONLY'] = '1' if args.preview_only else '0'
env['RELOADED_PROFILE_LAYOUT_ONLY'] = '1' if args.layout_only else '0'
accounts = []
for _, body in re.findall(r'"(\d+)"\s*\{([^{}]*)\}', (steam / 'config/loginusers.vdf').read_text()):
    fields = {k.lower(): v for k, v in re.findall(r'"([^"\n]+)"\s+"([^"\n]*)"', body)}
    if fields.get('accountname'):
        accounts.append(fields)
recent = [a for a in accounts if a.get('mostrecent') == '1']
if not recent and accounts:
    latest = max(int(a.get('timestamp', '0')) for a in accounts)
    recent = [a for a in accounts if int(a.get('timestamp', '0')) == latest and latest > 0]
if len(recent) == 1:
    env['SteamUser'] = recent[0]['accountname']
unit = 'reloaded-client-profile-' + uuid.uuid4().hex[:12] + '.scope'
command = ['systemd-run', '--user', '--scope', '--unit=' + unit, '-p', 'MemoryMax=8G', '-p', 'MemorySwapMax=2G',
           str(runtime), '--', str(proton), 'waitforexitandrun', str(installation / 'Reloaded-II.exe')]
started, child, group = time.monotonic(), None, None
samples = []
process_io = {}
try:
    with (output / 'stdout').open('w') as out, (output / 'stderr').open('w') as err:
        child = subprocess.Popen(command, cwd=installation, env=env, stdout=out, stderr=err)
        while child.poll() is None:
            if time.monotonic() - started > 360:
                raise TimeoutError('Client profiling exceeded360seconds.')
            if group is None:
                value = subprocess.run(['systemctl', '--user', 'show', unit, '-p', 'ControlGroup', '--value'], capture_output=True, text=True).stdout.strip()
                if value:
                    group = pathlib.Path('/sys/fs/cgroup') / value.lstrip('/')
            if group and group.exists():
                sample = {'elapsedSeconds': time.monotonic() - started}
                for name in ['memory.current', 'memory.peak', 'cpu.stat', 'io.stat']:
                    try:
                        sample[name] = (group / name).read_text().strip()
                    except OSError:
                        pass
                # io.stat is unavailable on some user scopes. Keep per-process final
                # counters as children exit instead of losing their completed I/O.
                try:
                    for pid in (group / 'cgroup.procs').read_text().split():
                        try:
                            process_io[pid] = {k: int(v) for k, v in re.findall(r'^(\w+):\s*(\d+)$',
                                (pathlib.Path('/proc') / pid / 'io').read_text(), re.M)}
                        except OSError:
                            pass
                    sample['processIoObservedTotals'] = {key: sum(row.get(key, 0) for row in process_io.values())
                        for key in ['rchar', 'wchar', 'syscr', 'syscw', 'read_bytes', 'write_bytes']}
                except OSError:
                    pass
                samples.append(sample)
            time.sleep(0.25)
finally:
    subprocess.run(['systemctl', '--user', 'stop', unit], capture_output=True, check=False)
    if child and child.poll() is None:
        child.wait(timeout=10)
    (output / 'host.json').write_text(json.dumps({'exitCode': child.returncode if child else None,
        'elapsedSeconds': time.monotonic() - started, 'samples': samples}, indent=2) + '\n')
print(json.dumps({'exitCode': child.returncode, 'output': str(output)}))
raise SystemExit(child.returncode)
