#!/usr/bin/env python3
"""Apply the minimal, version-matched FASM load-order fix to an owned library clone.

Supports the existing mod's 1.0.14-mem-buffers-2.0 source and upstream 1.0.16.
No native DLL, project target, package version or public API is changed.
"""
import argparse
import hashlib
import json
import pathlib

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--repo', type=pathlib.Path, required=True)
args = parser.parse_args()
path = args.repo.resolve() / 'Source/Reloaded.Assembler/Assembler.cs'
original = path.read_bytes()
if b'// Load the native image before competing for its low address space.' in original:
    parser.error('Fix is already applied; preserve the existing result.')
eol = b'\r\n' if b'\r\n' in original else b'\n'
for indent, calls in [(b'            ', [b'AllocateText(textSize, 3);', b'AllocateResult(resultSize, 3);']),
                      (b'        ', [b'AllocateText(textSize);', b'AllocateResult(resultSize);'])]:
    block = indent + b'// Attempt allocation of memory X times.' + eol + b''.join(indent + call + eol for call in calls) + eol
    anchor = indent + b'// Obtain delegates to FASM functions.'
    if original.count(block) != 1 or original.count(anchor) != 1:
        continue
    if original.index(block) > original.index(b'LoadLibraryW(fasmDllPath)'):
        parser.error('Source ordering differs from the reviewed version.')
    # Preserve existing bytes; inserted lines use the file's own line ending.
    replacement = indent + b'// Load the native image before competing for its low address space.' + eol
    replacement += b''.join(indent + call + eol for call in calls) + eol
    modified = original.replace(block, b'', 1).replace(anchor, replacement + anchor, 1)
    path.write_bytes(modified)
    print(json.dumps({'originalSha256': hashlib.sha256(original).hexdigest(),
                      'fixedSha256': hashlib.sha256(modified).hexdigest()}))
    break
else:
    parser.error('Unrecognized source; no change made. Review the library version first.')
