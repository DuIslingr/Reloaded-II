#!/usr/bin/env python3
"""Compare matched P3R/Femc startup after staging the verified assembler fix.

Requires the existing owned game and hookfix-loader10/11 plus private runtime
directories within it. Does not replace mod files or install runtimes.
"""
import argparse
import hashlib
import json
import pathlib
import re
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=pathlib.Path, required=True)
parser.add_argument('--output', type=pathlib.Path, required=True)
parser.add_argument('--prefix', required=True)
parser.add_argument('--assembler-sha256', required=True)
args = parser.parse_args()
root, output = args.root.resolve(), args.output.resolve()
if not (root / '.reloaded-p3r-owned').is_file() or output.exists():
    parser.error('Owned game and unused result filename required.')
if not re.fullmatch(r'[A-Za-z0-9_-]+', args.prefix):
    parser.error('Use a simple fresh trial prefix.')
folder = root / 'reloaded/Mods/reloaded.sharedlib.hooks/x64'
native_hash = hashlib.sha256((folder / 'FASMX64.DLL').read_bytes()).hexdigest()
if native_hash != '2e3ba7479e764206008e1dcd7754eca23e4f863ebef3f15d3e1df58bbee55497':
    parser.error('Restore the original native FASM image; no protection-flag experiment belongs in these measurements.')
order = ['10', '11', '11', '10', '10', '11', '11', '10', '10', '11', '11', '10']
result = {'completed': False, 'rows': [], 'nativeFasmSha256': native_hash,
          'fixedAssemblerSha256': args.assembler_sha256,
          'method': 'One warmup each, then five balanced fresh processes per runtime; warm OS filesystem; identical mods and fixed assembler; no forced GC.'}
runner = pathlib.Path(__file__).with_name('profile-p3r.py')
for index, version in enumerate(order):
    if hashlib.sha256((folder / 'Reloaded.Assembler.dll').read_bytes()).hexdigest() != args.assembler_sha256:
        raise ValueError('Fixed managed assembler changed during comparison')
    trial = args.prefix + '-' + str(index) + '-net' + version
    subprocess.run(['python', str(runner), '--root', str(root), '--loader-directory', str(root / ('hookfix-loader' + version)),
                    '--dotnet-root', str(root / ('runtime-compare-net' + version)), '--trial', trial, '--mode', 'femc'], check=True)
    path = root / trial / 'loader-profile.json'
    trace = json.loads(path.read_text())
    expected = '.NET 10.0.16' if version == '10' else '.NET 11.0.1'
    if trace['runtime'] != expected:
        raise ValueError('Unexpected runtime selected')
    images = trace['nativeAssemblerImages']
    if not isinstance(images, list) or not images or any(int(i['baseAddress'], 16) + i['imageBytes'] > 2**32 for i in images):
        raise ValueError('Native FASM image escaped its address range')
    span = next(e for e in trace['events'] if e['name'] == 'Initialize total')
    result['rows'].append({'index': index, 'runtime': trace['runtime'], 'warmup': index < 2, 'trial': trial,
                           'elapsedMs': span['elapsedMs'], 'allocatedBytes': span['allocatedBytes'],
                           'gen0': span['gen0'], 'gen1': span['gen1'], 'gen2': span['gen2'],
                           'nativeAssemblerImages': images,
                           'traceSha256': hashlib.sha256(path.read_bytes()).hexdigest()})
    output.write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result['rows'][-1]), flush=True)
result['completed'] = True
output.write_text(json.dumps(result, indent=2) + '\n')
