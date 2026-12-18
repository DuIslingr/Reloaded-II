#!/usr/bin/env python3
"""Run one isolated comparison probe in an idle, owned client Proton prefix."""
import argparse
import fcntl
import json
import os
import pathlib
import re
import subprocess
import time
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--program', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
parser.add_argument('arguments', nargs=argparse.REMAINDER)
args = parser.parse_args()
root, program, output = args.root.resolve(), args.program.resolve(), args.output.resolve()
if not (root / '.reloaded-client-stress-owned').is_file() or not program.is_file() or output.exists():
    parser.error('Owned client prefix, existing program and unused output required.')
comparison = root.parent
if not (comparison / '.reloaded-runtime-comparison-owned').is_file() or not program.is_relative_to(comparison) or not output.is_relative_to(comparison):
    parser.error('Program and results must remain in the owned comparison directory.')
compat = root / 'compat'
# Hold a lock for the whole run so two runners cannot both pass the scan below for the same prefix.
prefix_lock = (root / '.reloaded-runtime-probe.lock').open('a')
try:
    fcntl.flock(prefix_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
except OSError:
    parser.error('Owned prefix is already running.')
for proc in pathlib.Path('/proc').glob('[0-9]*'):
    try:
        if os.fsencode('STEAM_COMPAT_DATA_PATH=' + str(compat)) in (proc / 'environ').read_bytes().split(b'\0'):
            parser.error('Owned prefix is already running.')
    except OSError:
        pass
output.mkdir(parents=True)
steam = pathlib.Path.home() / '.local/share/Steam'
environment = os.environ.copy()
environment.update(STEAM_COMPAT_DATA_PATH=str(compat), STEAM_COMPAT_CLIENT_INSTALL_PATH=str(steam),
                   STEAM_COMPAT_INSTALL_PATH=str(root / 'installation'), STEAM_COMPAT_APP_ID='2161700',
                   SteamAppId='2161700', SteamGameId='2161700', WINEDLLOVERRIDES='dsound=b', PROTON_LOG='0')
for key in ['DOTNET_STARTUP_HOOKS', 'COREHOST_TRACE', 'COREHOST_TRACEFILE']:
    environment.pop(key, None)
# The Proton game fix uses this launch-context field even for console probes.
# Read only the selected account name; never include it in logs or result data.
accounts = []
login = steam / 'config/loginusers.vdf'
if login.is_file():
    for _, body in re.findall(r'"(\d+)"\s*\{([^{}]*)\}', login.read_text()):
        fields = {k.lower(): v for k, v in re.findall(r'"([^"\n]+)"\s+"([^"\n]*)"', body)}
        if fields.get('accountname'):
            accounts.append(fields)
recent = [a for a in accounts if a.get('mostrecent') == '1']
if not recent and accounts:
    latest = max(int(a.get('timestamp', '0')) for a in accounts)
    recent = [a for a in accounts if int(a.get('timestamp', '0')) == latest and latest > 0]
if len(recent) == 1:
    environment['SteamUser'] = recent[0]['accountname']
unit = 'reloaded-runtime-probe-' + uuid.uuid4().hex[:12] + '.scope'
arguments = args.arguments[1:] if args.arguments[:1] == ['--'] else args.arguments
command = ['systemd-run', '--user', '--scope', '--unit=' + unit, '-p', 'MemoryMax=8G', '-p', 'MemorySwapMax=2G',
           str(steam / 'steamapps/common/SteamLinuxRuntime_4/run'), '--',
           str(steam / 'compatibilitytools.d/Proton-CachyOS Latest/proton'), 'waitforexitandrun', str(program), *arguments]
started = time.monotonic()
try:
    with (output / 'stdout').open('w') as stdout, (output / 'stderr').open('w') as stderr:
        child = subprocess.Popen(command, env=environment, cwd=program.parent, stdout=stdout, stderr=stderr)
        try:
            code = child.wait(timeout=180)
        except subprocess.TimeoutExpired:
            code = None
finally:
    # Bounded cleanup, so the result below is still written.
    try:
        subprocess.run(['systemctl', '--user', 'stop', unit], check=False, capture_output=True, timeout=30)
    except subprocess.TimeoutExpired:
        pass
    if 'child' in locals() and child.poll() is None:
        try:
            child.wait(timeout=10)
        except subprocess.TimeoutExpired:
            child.kill()
(output / 'result.json').write_text(json.dumps({'exitCode': code, 'elapsedSeconds': time.monotonic() - started,
                                               'scope': unit, 'caveat': 'Elapsed includes Proton prefix startup, not just the measured method.'}, indent=2) + '\n')
raise SystemExit(code if code is not None else 124)
