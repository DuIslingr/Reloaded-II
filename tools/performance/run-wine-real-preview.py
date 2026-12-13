#!/usr/bin/env python3
"""Run matched real-data previews in an existing owned Proton prefix, with scoped resource observations."""
import argparse
import json
import os
import pathlib
import re
import subprocess
import time
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--prefix-root', type=pathlib.Path, required=True)
parser.add_argument('--share', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
parser.add_argument('--smoke', action='store_true')
parser.add_argument('--host-trace', action='store_true', help='Diagnostic-only host trace; excluded from final measurements.')
parser.add_argument('--bootstrap', type=pathlib.Path, help='Diagnostic-only framework-dependent bootstrap DLL.')
parser.add_argument('--startup-hook', type=pathlib.Path, help='Diagnostic-only process-local early exception hook.')
args = parser.parse_args()
prefix_root = args.prefix_root.resolve()
share = args.share.resolve()
installation = share / 'installation'
if not (prefix_root / '.reloaded-p3r-owned').is_file() or not (installation / '.reloaded-real-preview-owned').is_file():
    parser.error('Both the prefix root and installation copy require ownership markers.')
if args.output.exists():
    parser.error('Output must be unused.')
steam = pathlib.Path.home() / '.local/share/Steam'
proton = steam / 'compatibilitytools.d/Proton-CachyOS Latest/proton'
runtime = steam / 'steamapps/common/SteamLinuxRuntime_4/run'
env = os.environ.copy()
env.update({'STEAM_COMPAT_DATA_PATH': str(prefix_root / 'compat'), 'STEAM_COMPAT_CLIENT_INSTALL_PATH': str(steam),
            'STEAM_COMPAT_INSTALL_PATH': str(installation), 'STEAM_COMPAT_APP_ID': '2161700', 'SteamAppId': '2161700',
            'SteamGameId': '2161700', 'PROTON_LOG': '0', 'WINEDLLOVERRIDES': 'dsound=b',
            'DOTNET_ROOT': r'C:\Program Files\dotnet', 'DOTNET_ROOT_X64': r'C:\Program Files\dotnet'})
for key in ['COREHOST_TRACE', 'COREHOST_TRACEFILE', 'DOTNET_STARTUP_HOOKS']:
    env.pop(key, None)
# Match the existing owned prefix's ordinary Steam context, without logging account information.
login = steam / 'config/loginusers.vdf'
accounts = []
if login.is_file():
    for _, body in re.findall(r'"(\d+)"\s*\{([^{}]*)\}', login.read_text()):
        fields = {k.lower(): v for k, v in re.findall(r'"([^"\n]+)"\s+"([^"\n]*)"', body)}
        if fields.get('accountname'):
            accounts.append(fields)
recent = [account for account in accounts if account.get('mostrecent') == '1']
if not recent and accounts:
    latest = max(int(account.get('timestamp', '0')) for account in accounts)
    recent = [account for account in accounts if int(account.get('timestamp', '0')) == latest and latest > 0]
if len(recent) == 1:
    env['SteamUser'] = recent[0]['accountname']
order = ['before', 'after'] if args.smoke else ['before', 'after', 'after', 'before', 'before', 'after', 'after', 'before', 'before', 'after']
result = {'rows': [], 'success': False, 'protonVersion': (proton.parent / 'version').read_text().strip()}
for index, variant in enumerate(order):
    for proc in pathlib.Path('/proc').glob('[0-9]*'):
        try:
            if os.fsencode('STEAM_COMPAT_DATA_PATH=' + str(prefix_root / 'compat')) in (proc / 'environ').read_bytes().split(b'\0'):
                raise RuntimeError('Owned prefix is already in use; refusing to join another process.')
        except OSError:
            pass
    runner = share / (variant + '-build/publish/Reloaded.Mod.Performance.Windows.exe')
    run_id = uuid.uuid4().hex[:8]  # Unique per run so runs sharing a folder and output name never reuse artifacts.
    sample_output = share / f'wine-{args.output.stem}-{run_id}-{index}-{variant}.json'
    app_arguments = [str(runner), 'preview-install', 'Z:' + str(installation).replace('/', '\\'), 'Z:' + str(sample_output).replace('/', '\\')]
    if args.bootstrap:
        app_arguments = [str(prefix_root / 'compat/pfx/drive_c/Program Files/dotnet/dotnet.exe'),
                         'Z:' + str(args.bootstrap.resolve()).replace('/', '\\'),
                         'Z:' + str(sample_output).replace('/', '\\'),
                         'Z:' + str(runner.with_suffix('.dll')).replace('/', '\\'), *app_arguments[1:]]
    unit = 'reloaded-real-preview-' + uuid.uuid4().hex[:12] + '.scope'
    command = ['systemd-run', '--user', '--scope', '--unit=' + unit, '-p', 'MemoryMax=8G', '-p', 'MemorySwapMax=2G',
               str(runtime), '--', str(proton), 'waitforexitandrun', *app_arguments]
    stdout = share / f'wine-{args.output.stem}-{run_id}-{index}-{variant}.stdout'
    stderr = share / f'wine-{args.output.stem}-{run_id}-{index}-{variant}.stderr'
    if args.startup_hook:
        env['DOTNET_STARTUP_HOOKS'] = 'Z:' + str(args.startup_hook.resolve()).replace('/', '\\')
        env['RELOADED_EARLY_DIAGNOSTIC'] = 'Z:' + str(sample_output).replace('/', '\\') + '.early'
    if args.host_trace:
        env['COREHOST_TRACE'] = '1'
        env['COREHOST_TRACEFILE'] = 'Z:' + str(share / f'wine-{args.output.stem}-{run_id}-{index}-{variant}-host.txt').replace('/', '\\')
    samples = []
    started = time.monotonic()
    child = None
    try:
        with stdout.open('w') as out, stderr.open('w') as err:
            child = subprocess.Popen(command, env=env, stdout=out, stderr=err)
            group = None
            while child.poll() is None:
                if time.monotonic() - started > 180:
                    raise TimeoutError('Wine preview exceeded180seconds.')
                if group is None:
                    value = subprocess.run(['systemctl', '--user', 'show', unit, '-p', 'ControlGroup', '--value'], capture_output=True, text=True, timeout=10).stdout.strip()
                    if value:
                        group = pathlib.Path('/sys/fs/cgroup') / value.lstrip('/')
                if group and group.exists():
                    sample = {'elapsedSeconds': time.monotonic() - started}
                    for name in ['memory.current', 'memory.peak', 'cpu.stat', 'io.stat']:
                        try:
                            sample[name] = (group / name).read_text().strip()
                        except OSError:
                            pass
                    samples.append(sample)
                time.sleep(0.1)
        if child.returncode != 0:
            raise RuntimeError(f'Wine preview failed (exit{child.returncode}); see its scoped stdout/stderr artifacts.')
        data = json.loads(sample_output.read_text(encoding='utf-8-sig'))
        result['rows'].append({'index': index, 'variant': variant, 'data': data, 'hostSamples': samples})
        args.output.write_text(json.dumps(result, indent=2) + '\n')
        print(variant, len(data['rows']), round(sum(r['elapsedMs'] for r in data['rows']), 2), flush=True)
    finally:
        # Bounded cleanup that cannot replace the original exception.
        try:
            subprocess.run(['systemctl', '--user', 'stop', unit], capture_output=True, check=False, timeout=30)
        except subprocess.TimeoutExpired:
            pass
        if child and child.poll() is None:
            try:
                child.wait(timeout=10)
            except subprocess.TimeoutExpired:
                child.kill()
result['success'] = True
args.output.write_text(json.dumps(result, indent=2) + '\n')
