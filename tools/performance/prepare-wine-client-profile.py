#!/usr/bin/env python3
"""Prepare an instrumented source copy for bounded, rendered Wine client profiling."""
import argparse
import hashlib
import json
import pathlib
import shutil

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--destination', type=pathlib.Path, required=True)
args = parser.parse_args()
repo = pathlib.Path(__file__).resolve().parents[2]
destination = args.destination.resolve()
if destination.exists():
    parser.error('Destination must be unused.')
destination.mkdir(parents=True)
(destination / '.reloaded-client-profile-owned').touch()
snapshot = destination / 'source'
shutil.copytree(repo / 'source', snapshot, ignore=shutil.ignore_patterns('bin', 'obj', 'Output', '.vs', '.git'))
manifest = {}

def patch(relative, replacements):
    path = snapshot / relative
    original = path.read_bytes()
    text = original.decode('utf-8-sig').replace('\r\n', '\n')
    for old, new in replacements:
        if text.count(old) != 1:
            raise ValueError(f'{relative}: expected one match for {old[:80]!r}')
        text = text.replace(old, new)
    path.write_text(text)
    manifest[relative] = {'originalSha256': hashlib.sha256(original).hexdigest(),
                          'instrumentedSha256': hashlib.sha256(path.read_bytes()).hexdigest()}

patch('Reloaded.Mod.Launcher/App.xaml.cs', [
    ('public App() => this.Startup += OnStartup;', 'public App() { Lib.ClientResourceProfile.Start(); this.Startup += OnStartup; }'),
    ('var window = new MainWindow();', 'var window = new MainWindow();\n        window.Loaded += (_, _) => ClientProfileAutomation.Run(window);')])
patch('Reloaded.Mod.Launcher.Lib/Setup.cs', [
    ('            await CheckForMissingDependenciesAsync();', '            ClientResourceProfile.Mark("dependency-check-omitted-in-owned-test"); // No runtime installation in profiling runs.\n            // await CheckForMissingDependenciesAsync();'),
    ('            backgroundTasks.Add(Task.Run(CheckForUpdatesAsync));', '            ClientResourceProfile.Mark("unrelated-update-checks-omitted-in-owned-test");'),
    ('            backgroundTasks.Add(DoSanityTests());', '            ClientResourceProfile.Mark("bootstrapper-sanity-writes-omitted-in-owned-test");')])
patch('Reloaded.Mod.Launcher/Pages/SplashPage.xaml.cs', [
    ('    private void UpdateText(string newText)\n    {', '    private void UpdateText(string newText)\n    {\n        Lib.ClientResourceProfile.Mark("startup: " + newText);')])
patch('Reloaded.Mod.Launcher.Lib/Models/ViewModel/DownloadPackagesViewModel.cs', [
    ('        var localTokenSource = CurrentSearchTokenSource;', '        var localTokenSource = CurrentSearchTokenSource;\n        Interlocked.Increment(ref ClientResourceProfile.ActiveSearches);\n        ClientResourceProfile.Mark("search-start");'),
    # A search whose deadline passes after the provider returned skips the assignment without throwing; count it too,
    # or the previous catalogue would be recorded as this provider's. A search replaced by a newer one is not a timeout.
    ('                SearchResult = new BatchObservableCollection<IDownloadablePackage>(searchTuples);',
     '                SearchResult = new BatchObservableCollection<IDownloadablePackage>(searchTuples);\n            else if (ReferenceEquals(localTokenSource, CurrentSearchTokenSource))\n                Interlocked.Increment(ref ClientResourceProfile.TimedOutSearches);'),
    ('        catch (OperationCanceledException) when (localTokenSource.IsCancellationRequested) { }',
     '        catch (OperationCanceledException) when (localTokenSource.IsCancellationRequested) { if (ReferenceEquals(localTokenSource, CurrentSearchTokenSource)) Interlocked.Increment(ref ClientResourceProfile.TimedOutSearches); }\n        finally { Interlocked.Decrement(ref ClientResourceProfile.ActiveSearches); ClientResourceProfile.Mark("search-stop"); }')])
patch('Reloaded.Mod.Loader.Update/Providers/Web/WebDownloadablePackage.cs', [
    ('        /* Extract to Temp Directory */', '        System.Diagnostics.Trace.WriteLine("RELOADED_PROFILE archive-transfer-complete");\n        /* Extract to Temp Directory */'),
    ('        /* Get name of package. */', '        System.Diagnostics.Trace.WriteLine("RELOADED_PROFILE archive-extract-complete");\n        /* Get name of package. */'),
    ('            await archiveStream.CopyToAsyncEx(fileStream, 262144, progress, FileSize.GetValueOrDefault(1), cancellation).ConfigureAwait(false);',
     '            await archiveStream.CopyToAsyncEx(fileStream, 262144, progress, FileSize.GetValueOrDefault(1), cancellation).ConfigureAwait(false);\n            System.Diagnostics.Trace.WriteLine("RELOADED_PROFILE archive-body-bytes " + fileStream.Length);')])
for name, project in [('ClientResourceProfile.cs', 'Reloaded.Mod.Launcher.Lib'), ('ClientProfileAutomation.cs', 'Reloaded.Mod.Launcher')]:
    shutil.copy2(repo / 'tools/performance' / name, snapshot / project / name)
(destination / 'instrumentation-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
print(destination)
