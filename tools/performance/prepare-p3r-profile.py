#!/usr/bin/env python3
"""Prepare an instrumented source snapshot; never modify production source."""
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
(destination / '.reloaded-loader-profile-owned').touch()
snapshot = destination / 'source'
shutil.copytree(repo / 'source', snapshot,
                ignore=shutil.ignore_patterns('bin', 'obj', 'Output', '.vs', '.git'))
manifest = {}

def patch(relative, replacements):
    path = snapshot / relative
    original = path.read_bytes()
    text = original.decode('utf-8-sig').replace('\r\n', '\n')
    for old, new in replacements:
        if text.count(old) != 1:
            raise ValueError(f'{relative}: expected one match for {old[:100]!r}, got {text.count(old)}')
        text = text.replace(old, new)
    path.write_text(text)
    manifest[relative] = {'originalSha256': hashlib.sha256(original).hexdigest(),
                          'instrumentedSha256': hashlib.sha256(path.read_bytes()).hexdigest()}

entry_source = (snapshot / 'Reloaded.Mod.Loader/EntryPoint.cs').read_text(encoding='utf-8-sig')
signal_line = ('        _reloadedMappedFile.SetInitialized(true);' if '_reloadedMappedFile.SetInitialized(true);' in entry_source
               else '        CompleteInitialization(setupCompleted: true);')
patch('Reloaded.Mod.Loader/EntryPoint.cs', [
    ('        _reloadedMappedFile = new ReloadedMappedFile(_process.Id);',
     '        LoaderProfile.Begin();\n        using var profileInitialize = LoaderProfile.Measure("Initialize total");\n        _reloadedMappedFile = new ReloadedMappedFile(_process.Id);'),
    (signal_line,
     '        using (LoaderProfile.Measure("Set initialized signal"))\n    ' + signal_line + '\n        LoaderProfile.Point("Initialized signal set");'),
    ('        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;',
     '        using var profileGcRegion = LoaderProfile.Measure("Post-signal GC region");\n        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;'),
    ('        GC.RemoveMemoryPressure(nint.MaxValue);',
     '        GC.RemoveMemoryPressure(nint.MaxValue);\n        profileGcRegion.Dispose();'),
    ('        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);',
     '        using (LoaderProfile.Measure("Post-signal full compacting GC"))\n            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);'),
    ('        GC.Collect(0, GCCollectionMode.Forced, false);',
     '        using (LoaderProfile.Measure("Post-signal gen0 GC"))\n            GC.Collect(0, GCCollectionMode.Forced, false);'),
    ('        return 0; // Server is no longer part of mod loader, return 0 port.',
     '        LoaderProfile.Point("Initialize work complete");\n        profileInitialize.Dispose();\n        LoaderProfile.Flush();\n        return 0; // Server is no longer part of mod loader, return 0 port.'),
    ('                _loader.LoadWithExportsIntoCurrentALC("reloaded.sharedlib.hooks");',
     '                using var profileHooks = LoaderProfile.Measure("Load shared Hooks");\n                _loader.LoadWithExportsIntoCurrentALC("reloaded.sharedlib.hooks");'),
    ('        long initialTime = _stopWatch.ElapsedMilliseconds;',
     '        using var profileTimed = LoaderProfile.Measure(text);\n        long initialTime = _stopWatch.ElapsedMilliseconds;'),
])
patch('Reloaded.Mod.Loader/Loader.cs', [
    ('    public void LoadForCurrentProcess()\n    {',
     '    public void LoadForCurrentProcess()\n    {\n        using var profile = LoaderProfile.Measure("LoadForCurrentProcess");'),
    ('    public void LoadForAppConfig(IApplicationConfig applicationConfig)\n    {',
     '    public void LoadForAppConfig(IApplicationConfig applicationConfig)\n    {\n        using var profile = LoaderProfile.Measure("LoadForAppConfig");'),
    ('        var allModsForApplication  = ApplicationConfig.GetAllMods(Application, out var allMods, LoaderConfig.GetModConfigDirectory());',
     '        using var profileDiscovery = LoaderProfile.Measure("Discover app mods");\n        var allModsForApplication  = ApplicationConfig.GetAllMods(Application, out var allMods, LoaderConfig.GetModConfigDirectory());\n        profileDiscovery.Dispose();'),
    ('        Manager.LoaderApi.OnModLoaderInitialized();',
     '        LoaderProfile.InitializedCallbacks(Manager.LoaderApi.OnModLoaderInitialized);'),
    ('        // Cache configuration paths for all mods.',
     '        using var profileDependencies = LoaderProfile.Measure("Resolve and start mods");\n        using var profilePaths = LoaderProfile.Measure("Build config path dictionary");\n        // Cache configuration paths for all mods.'),
    ('        // Get dependencies, sort and load in order.',
     '        profilePaths.Dispose();\n        using var profileResolve = LoaderProfile.Measure("Resolve and sort dependencies");\n        // Get dependencies, sort and load in order.'),
    ('        Manager.LoadMods(modPaths);',
     '        profileResolve.Dispose();\n        using var profileStart = LoaderProfile.Measure("Prepare and start all mods");\n        Manager.LoadMods(modPaths);'),
    ('    private IApplicationConfig FindThisApplication()\n    {',
     '    private IApplicationConfig FindThisApplication()\n    {\n        using var profile = LoaderProfile.Measure("Find application");'),
])
patch('Reloaded.Mod.Loader/Mods/PluginManager.cs', [
    ('            watch.Restart();',
     '            watch.Restart();\n            using var profileMod = LoaderProfile.Measure("Prepare and start mod", mod.Config.ModId);'),
    ('            var config = mod.Config;',
     '            using var profilePlugin = LoaderProfile.Measure("Load mod plugin context", mod.Config.ModId);\n            var config = mod.Config;'),
])
profile = repo / 'tools/performance/LoaderProfile.cs'
shutil.copy2(profile, snapshot / 'Reloaded.Mod.Loader/LoaderProfile.cs')
manifest['LoaderProfile.cs'] = {'sha256': hashlib.sha256(profile.read_bytes()).hexdigest()}
(destination / 'instrumentation-manifest.json').write_text(json.dumps(manifest, indent=2) + '\n')
print(destination)
