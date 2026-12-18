#!/usr/bin/env python3
"""Run one bounded loader attribution capture in an already owned game copy."""
import argparse
import hashlib
import json
import os
import pathlib
import re
import subprocess
import sys
import time
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--loader-directory', type=pathlib.Path, required=True)
parser.add_argument('--trial', required=True)
parser.add_argument('--mode', choices=['femc', 'essentials'], default='femc')
parser.add_argument('--dotnet-root', type=pathlib.Path, help='Private runtime inside the owned game root.')
parser.add_argument('--observe-after-init-seconds', type=int, default=0, help='Keep the owned game alive for a bounded observation after initialization.')
parser.add_argument('--observe-startup-gc', action='store_true', help='Wait for the GC probe\'s bounded30-second observation, rather than stopping at initialization.')
args = parser.parse_args()
if not 0 <= args.observe_after_init_seconds <= 120 or (args.observe_startup_gc and args.observe_after_init_seconds):
    parser.error('Observation must be 0–120 seconds and separate from the GC observation mode.')
root = args.root.resolve()
loader = args.loader_directory.resolve() / 'Reloaded.Mod.Loader.dll'
if not (root / '.reloaded-p3r-owned').is_file() or not loader.is_file() or not loader.is_relative_to(root):
    parser.error('Requires an owned root and a diagnostic loader inside it.')
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.trial) or (root / args.trial).exists():
    parser.error('Requires a simple unused trial name.')

# Never join a prefix already in use: that could profile another process or
# change its loader setting. Only process environment fields needed for ownership
# are read, never account or command-line data.
for proc in pathlib.Path('/proc').glob('[0-9]*'):
    try:
        values = (proc / 'environ').read_bytes().split(b'\0')
    except (OSError, PermissionError):
        continue
    if os.fsencode('STEAM_COMPAT_DATA_PATH=' + str(root / 'compat')) in values:
        parser.error('The owned Proton prefix still has running processes; stop its specific scope first.')

def win(path):
    return 'Z:' + str(path).replace('/', '\\')

profile = root / 'compat/pfx/drive_c/users/steamuser/AppData/Roaming/Reloaded-Mod-Loader-II/ReloadedII.json'
config = json.loads(profile.read_text(encoding='utf-8-sig'))
original_loader = config['LoaderPath64']
trial = root / args.trial
trace = trial / 'loader-profile.json'
unit = 'reloaded-p3r-profile-' + uuid.uuid4().hex[:12] + '.scope'
env = os.environ.copy()
env['RELOADED_PERF_LOADER_TRACE'] = win(trace)
runner = pathlib.Path(__file__).with_name('run-p3r.py')
command = ['systemd-run', '--user', '--scope', '--unit=' + unit,
           '-p', 'MemoryMax=8G', '-p', 'MemorySwapMax=2G',
           sys.executable, str(runner), '--root', str(root), '--mode', args.mode, '--trial', args.trial]
if args.dotnet_root:
    private_runtime = args.dotnet_root.resolve()
    if not private_runtime.is_relative_to(root) or not (private_runtime / 'dotnet.exe').is_file():
        parser.error('Private runtime must be inside the owned game root.')
    command.extend(['--dotnet-root', str(private_runtime)])
samples = []
group = None
started = time.monotonic()
success = False
child = None
observation_started = None

def sample(group):
    row = {'elapsedSeconds': time.monotonic() - started}
    for name in ['memory.current', 'memory.peak', 'cpu.stat', 'io.stat']:
        try:
            row[name] = (group / name).read_text().strip()
        except OSError:
            pass
    # Linux process I/O and CPU are game-process totals, not loader-only counters.
    games = []
    for file in group.rglob('cgroup.procs'):
        for pid in file.read_text().split():
            p = pathlib.Path('/proc') / pid
            try:
                # Unreal can rename the main thread to GameThread after startup.
                # Read only argv[0], never unrelated process arguments.
                executable = (p / 'cmdline').read_bytes().split(b'\0', 1)[0].decode(errors='replace')
                if (p / 'comm').read_text().strip() != 'P3R.exe' and executable.replace('\\', '/').rsplit('/', 1)[-1].lower() != 'p3r.exe':
                    continue
                stat = (p / 'stat').read_text().rsplit(')', 1)[1].split()
                game = {'pid': int(pid), 'cpuSeconds': (int(stat[11]) + int(stat[12])) / os.sysconf('SC_CLK_TCK'),
                        'rssBytes': int(stat[21]) * os.sysconf('SC_PAGE_SIZE')}
                try:
                    game['io'] = dict((key, int(value)) for key, value in
                                      (line.split(':', 1) for line in (p / 'io').read_text().splitlines()))
                except OSError:
                    pass
                games.append(game)
            except (OSError, ValueError, IndexError):
                continue
    row['gameProcesses'] = games
    return row

try:
    config['LoaderPath64'] = win(loader)
    profile.write_text(json.dumps(config, indent=2) + '\n')
    with (root / (args.trial + '-driver.log')).open('w') as log:
        child = subprocess.Popen(command, env=env, stdout=log, stderr=subprocess.STDOUT)
        while time.monotonic() - started < 60 + args.observe_after_init_seconds:
            if group is None:
                value = subprocess.run(['systemctl', '--user', 'show', unit, '-p', 'ControlGroup', '--value'],
                                       capture_output=True, text=True).stdout.strip()
                if value:
                    group = pathlib.Path('/sys/fs/cgroup') / value.lstrip('/')
            if group is not None and group.exists():
                samples.append(sample(group))
            if trace.exists():
                data = json.loads(trace.read_text())
                initialized = any(e['name'] == 'Initialize work complete' for e in data['events'])
                if not initialized:
                    raise RuntimeError('Trace did not complete loader initialization.')
                if args.observe_startup_gc and not any(e['name'] == 'Observation complete' for e in data['events']):
                    time.sleep(0.1)
                    continue
                if args.observe_after_init_seconds:
                    if observation_started is None:
                        observation_started = time.monotonic()
                    if child.poll() is not None or not samples or not samples[-1]['gameProcesses']:
                        raise RuntimeError('Owned game exited or could not be tracked during post-initialization observation.')
                    if time.monotonic() - observation_started < args.observe_after_init_seconds:
                        time.sleep(0.1)
                        continue
                # Initialization and every requested observation have finished.
                success = True
                # The ordinary logger flushes every 250 ms. Keep this delay
                # outside the trace/resource window to retain its final lines.
                time.sleep(1.2)
                break
            if child.poll() is not None:
                raise RuntimeError('Runner exited before writing a completed loader trace.')
            time.sleep(0.1)
        else:
            raise TimeoutError('No completed loader trace within 60 seconds.')
finally:
    # Stop only the scope created by this invocation. Never stop Steam or other prefixes.
    subprocess.run(['systemctl', '--user', 'stop', unit], check=False, capture_output=True)
    try:
        if child is not None:
            try:
                child.wait(timeout=10)
            except subprocess.TimeoutExpired:
                child.terminate()
                try:
                    child.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    child.kill()
    finally:
        # Always put the user's loader setting back, even if stopping the child failed.
        current = json.loads(profile.read_text(encoding='utf-8-sig'))
        current['LoaderPath64'] = original_loader
        profile.write_text(json.dumps(current, indent=2) + '\n')
    if trial.exists():
        (trial / 'host-resources.json').write_text(json.dumps({
            'completedTrace': success, 'stoppedOwnedScope': unit,
            'loaderSha256': hashlib.sha256(loader.read_bytes()).hexdigest(),
            'profileRunnerSha256': hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest(),
            'pollIntervalSeconds': 0.1, 'samples': samples,
            'observedStartupGc': args.observe_startup_gc,
            'postInitializationObservationSeconds': args.observe_after_init_seconds,
            'postTraceLogFlushWaitSeconds': 1.2,
            'caveat': 'Whole game/scope counters include Proton, graphics and mod work; not loader-only resource usage.'
        }, indent=2) + '\n')
if success:
    print(json.dumps({'trial': args.trial, 'completedTrace': True, 'resourceSamples': len(samples)}))
