#!/usr/bin/env python3
"""Launch an explicitly staged, owned P3R test copy through Steam Runtime/Proton."""
import argparse
import hashlib
import json
import os
import pathlib
import re
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--mode', choices=['control', 'essentials', 'femc'], required=True)
parser.add_argument('--trial', required=True)
parser.add_argument('--builtin-dxgi', action='store_true', help='Test Wine builtin DXGI instead of the default graphics path')
parser.add_argument('--dotnet-root', type=pathlib.Path, help='Private Windows runtime inside the owned test root; process-only.')
args = parser.parse_args()
root = args.root.resolve()
if not (root / '.reloaded-p3r-owned').is_file():
    parser.error('Requires the marker in an independently staged test installation.')
if args.dotnet_root:
    args.dotnet_root = args.dotnet_root.resolve()
    if not args.dotnet_root.is_relative_to(root) or not (args.dotnet_root / 'dotnet.exe').is_file():
        parser.error('Private runtime must be staged inside the owned game root.')
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.trial):
    parser.error('Trial must be a simple, unused directory name.')
trial = root / args.trial
trial.mkdir()
game = root / 'game'
exe = game / 'P3R/Binaries/Win64/P3R.exe'
install = root / 'reloaded'
compat = root / 'compat'
profile = compat / 'pfx/drive_c/users/steamuser/AppData/Roaming/Reloaded-Mod-Loader-II'
app_path = install / 'Apps/p3r.exe/AppConfig.json'
for path in [exe, install, profile, app_path]:
    if not path.exists() or not path.resolve().is_relative_to(root):
        parser.error(f'Missing or external test path: {path}')

def win(path):
    return 'Z:' + str(path.resolve()).replace('/', '\\')

app = json.loads(app_path.read_text(encoding='utf-8-sig'))
app.update({'AppLocation': win(exe), 'DontInject': False,
            'EnabledMods': ['p3rpc.essentials', 'UnrealEssentials'] if args.mode == 'essentials'
            else ([] if args.mode == 'control' else ['p3rpc.femc'])})
app_path.write_text(json.dumps(app, indent=2) + '\n')
config_path = profile / 'ReloadedII.json'
config = json.loads(config_path.read_text(encoding='utf-8-sig'))
config.update({'ShowConsole': False, 'SkipWineLaunchWarning': True, 'LoaderSetupTimeout': 30000})
config_path.write_text(json.dumps(config, indent=2) + '\n')

steam = pathlib.Path.home() / '.local/share/Steam'
proton = steam / 'compatibilitytools.d/Proton-CachyOS Latest/proton'
runtime = steam / 'steamapps/common/SteamLinuxRuntime_4/run'
env = os.environ.copy()
env.update({'STEAM_COMPAT_DATA_PATH': str(compat),
            'STEAM_COMPAT_CLIENT_INSTALL_PATH': str(steam),
            'STEAM_COMPAT_INSTALL_PATH': str(game),
            'STEAM_COMPAT_APP_ID': '2161700', 'SteamAppId': '2161700',
            'SteamGameId': '2161700', 'SteamOverlayGameId': '2161700',
            'PROTON_LOG': '0',
            'DOTNET_ROOT': r'C:\Program Files\dotnet',
            'DOTNET_ROOT_X64': r'C:\Program Files\dotnet',
            'WINEDLLOVERRIDES': 'dsound=b' if args.mode == 'control' else 'dsound=n,b'})
if args.dotnet_root:
    env['DOTNET_ROOT'] = env['DOTNET_ROOT_X64'] = win(args.dotnet_root)
for key in ['COREHOST_TRACE', 'COREHOST_TRACEFILE', 'DOTNET_STARTUP_HOOKS']:
    env.pop(key, None)
if args.builtin_dxgi:
    env['WINEDLLOVERRIDES'] += ';dxgi=b'

# Proton's ordinary Steam launch context includes the account name. Read only that
# field for the most-recent account; never print it or include it in the result.
login = steam / 'config/loginusers.vdf'
accounts = []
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
    env['SteamUser'] = recent[0]['accountname']
elif not env.get('SteamUser'):
    parser.error('Steam launch account unavailable; sign in before running the test.')

app_args = [str(exe), '-windowed', '-ResX=1280', '-ResY=720']
command = [str(runtime), '--', str(proton), 'waitforexitandrun', *app_args]
record = {'mode': args.mode, 'startedUnix': time.time(), 'startedMonotonic': time.monotonic(),
          'command': command, 'compatData': str(compat), 'overrides': env['WINEDLLOVERRIDES'],
          'verboseHostTrace': False, 'protonLog': False,
          'protonVersion': (proton.parent / 'version').read_text().strip(),
          'runnerSha256': hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest()}
record['diagnosticLoaderTrace'] = bool(env.get('RELOADED_PERF_LOADER_TRACE'))
record['privateDotnetRoot'] = str(args.dotnet_root) if args.dotnet_root else None
loader_path = config.get('LoaderPath64', '')
if loader_path.lower().startswith('z:'):
    host_loader_path = pathlib.Path(loader_path[2:].replace('\\', '/'))
    if host_loader_path.is_file() and host_loader_path.resolve().is_relative_to(root):
        record['loaderSha256'] = hashlib.sha256(host_loader_path.read_bytes()).hexdigest()
femc_config = install / 'User/Mods/p3rpc.femc/Config.json'
ue_config = install / 'User/Mods/Unreal.UE4SS.Reloaded/Config.json'
record['modSettings'] = {
    # Other modes may not install this mod; record its settings as absent (null) then.
    'femc': {k: json.loads(femc_config.read_text()).get(k, True) if femc_config.exists() else None
             for k in ['DeckCompatibilitySwitch', 'EnableTitleMenu']},
    'ue4ssObjectCache': json.loads(ue_config.read_text()).get('UseUObjectArrayCache', True)
    if ue_config.exists() else True}
(trial / 'launch.json').write_text(json.dumps(record, indent=2) + '\n')
os.chdir(exe.parent)
os.execvpe(command[0], command, env)
