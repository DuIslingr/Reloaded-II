#!/usr/bin/env python3
"""Bundle matched loader publishes, official launcher and isolated Windows probes."""
import argparse, hashlib, json, pathlib, shutil, subprocess, zipfile
ROOT=pathlib.Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--smoke',action='store_true')
parser.add_argument('--dismiss-prerequisites',action='store_true',help='Close the prerequisite warning after recording it; do not install runtimes')
parser.add_argument('--modes',nargs='+',choices=['r2r','inject','ui'],default=['r2r','inject','ui'])
parser.add_argument('--completion',help='Unused completion filename for this run')
args=parser.parse_args()
out=ROOT/'artifacts/performance/windows-remaining'
shutil.copy2(ROOT/'source/Reloaded.Mod.Loader.Tests/HelloWorld64.exe',out/'end-to-end-fd/HelloWorld64.exe')
shutil.copy2(ROOT/'source/Reloaded.Mod.Performance.UiProbe/bin/x64/Release/net9.0-windows/Reloaded.Mod.Performance.UiProbe.dll',out/'ui-probe.dll')
with zipfile.ZipFile(out/'remaining.zip.pending','w',zipfile.ZIP_DEFLATED,compresslevel=1) as z:
    trees={
        'portable':ROOT/'artifacts/performance/winboat-transfer/portable',
        'windows':out/'windows-fd', 'end-to-end':out/'end-to-end-fd',
        'loader-il':out/'loader-il-shipping', 'loader-r2r':out/'loader-r2r',
        'official':out/'official/release', 'hooks':out/'hooks',
        'dotnet':out/'dotnet', 'app-local-vc':out/'app-local-vc',
    }
    for label,directory in trees.items():
        if not directory.is_dir(): raise FileNotFoundError(directory)
        for path in sorted(directory.rglob('*')):
            if path.is_file(): z.write(path,pathlib.PurePosixPath(label)/path.relative_to(directory))
    z.write(out/'ui-probe.dll','ui-probe.dll')
(out/'remaining.zip.pending').replace(out/'remaining.zip')
hashes={str(p.relative_to(ROOT)):hashlib.sha256(p.read_bytes()).hexdigest() for p in [
    ROOT/'source/Reloaded.Mod.Performance.Windows/Program.cs',ROOT/'source/Reloaded.Mod.Performance.EndToEnd/Program.cs',
    ROOT/'source/Reloaded.Mod.Performance.Fixtures/Slow/Mod.cs',ROOT/'source/Reloaded.Mod.Performance.UiProbe/StartupHook.cs',
    ROOT/'tools/performance/run-windows-remaining.ps1']}
manifest={'sourceCommit':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),
          'sha256':hashlib.sha256((out/'remaining.zip').read_bytes()).hexdigest(),'sourceHashes':hashes,
          'officialReleaseUrl':'https://github.com/Reloaded-Project/Reloaded-II/releases/download/1.31.0/Release.zip',
          'officialReleaseSha256':hashlib.sha256((out/'official/Release.zip').read_bytes()).hexdigest(),
          'hooksVersion':'1.16.3','hooksSha256':hashlib.sha256((out/'official/Reloaded.Hooks.ReloadedII1.16.3.7z').read_bytes()).hexdigest(),
          'vcSourceUrl':'https://aka.ms/vs/17/release/vc_redist.x64.exe',
          'vcSha256':hashlib.sha256((out/'official/vc_redist.x64.exe').read_bytes()).hexdigest()}
(out/'remaining-manifest.json').write_text(json.dumps(manifest,indent=2)+'\n')
shutil.copy2(ROOT/'tools/performance/run-windows-remaining.ps1',out/'run-windows-remaining.ps1')
options={'completion':args.completion or ('remaining-smoke.json' if args.smoke else 'remaining-full.json'),
         'samples':1 if args.smoke else 5,'sizes':[50] if args.smoke else [50,200,500],
         'modes':args.modes,'uiTimeout':40 if args.smoke else 90,'smoke':args.smoke}
options['dismissPrerequisites']=args.dismiss_prerequisites
(out/'remaining-options.json').write_text(json.dumps(options,indent=2)+'\n')
print(f"Prepared {(out/'remaining.zip').stat().st_size/1e6:.1f} MB; result {options['completion']}")
