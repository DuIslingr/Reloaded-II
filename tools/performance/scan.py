#!/usr/bin/env python3
"""Reproducible lexical signals, not a vulnerability or performance verdict."""
import argparse, json, pathlib, re
ROOT = pathlib.Path(__file__).resolve().parents[2] if "__file__" in globals() and pathlib.Path(__file__).exists() else pathlib.Path.cwd()
PROJECTS = ["Reloaded.Mod.Loader", "Reloaded.Mod.Loader.IO", "Reloaded.Mod.Launcher.Lib", "Reloaded.Mod.Launcher", "Reloaded.Mod.Loader.Update"]
RECIPES = {
"IndexOf literal, no comparison": r'\.IndexOf\("[^"]+"\)',
"Substring": r'\.Substring\(',
"StartsWith/EndsWith literal, no comparison": r'\.(StartsWith|EndsWith)\("[^"]+"\)',
"Contains literal (receiver needs review)": r'\.Contains\("[^"]+"\)',
"StartsWith/EndsWith/Contains all": r'\.(StartsWith|EndsWith|Contains)\s*\(',
"ToLower/ToUpper parameterless": r'\.(ToLower|ToUpper)\(\)',
"Replace": r'\.Replace\(',
"Replace chain of three": r'\.Replace\(.*\.Replace\(.*\.Replace\(',
"params": r'params ',
"All/Any": r'\.(All|Any)\(',
"All/Any char predicate": r'\.(All|Any)\(char\.',
"new Dictionary/List": r'new (Dictionary|List)<',
"new List excluding static/readonly": r'^(?!.*(?:static|readonly)).*new List<',
"new Dictionary excluding static/readonly": r'^(?!.*(?:static|readonly)).*new Dictionary<',
"static readonly Dictionary": r'static readonly Dictionary<',
"static readonly FrozenDictionary": r'static readonly FrozenDictionary<',
"StringComparer.CurrentCulture": r'StringComparer.CurrentCulture',
"Select/Where/OrderBy/GroupBy": r'\.(Select|Where|OrderBy|GroupBy)\(',
"Select/Where/Cast/Take/Aggregate": r'\.(Select|Where|Cast|Take|Aggregate)\(',
"ToList/ToArray": r'\.(ToList|ToArray)\(',
"RegexOptions.Compiled": r'RegexOptions.Compiled',
"GeneratedRegex": r'GeneratedRegex',
"new Regex": r'new Regex\(',
"unsealed class lexical candidates": r'^\s*(?:(?:public|internal|private|protected|file)\s+)?(?:partial\s+)?class ',
"sealed class": r'sealed class',
"IEquatable": r': IEquatable',
"new HttpClient": r'new HttpClient\(',
"new JsonSerializerOptions excluding static/readonly": r'^(?!.*(?:static|readonly)).*new JsonSerializerOptions',
"JsonSerializer serialize/deserialize": r'JsonSerializer\.(?:Serialize|Deserialize)',
"async void excluding event text": r'^(?!.*event).*async void',
"async": r'\basync\b',
"await": r'\bawait\b',
"ConfigureAwait(false)": r'ConfigureAwait\(false\)',
"Result/Wait/GetAwaiter().GetResult": r'\.Result\b|\.Wait\(|GetAwaiter\(\)\.GetResult\(',
"ValueTask": r'\bValueTask\b',
"Task.Run": r'Task\.Run',
"SynchronizationContext.Send/Dispatcher.Invoke candidates": r'\.Send\(|Dispatcher\.Invoke',
"Thread.Sleep": r'Thread\.Sleep',
"GC.Collect/AddMemoryPressure": r'GC\.(Collect|AddMemoryPressure)',
"stackalloc": r'\bstackalloc\b',
"new byte/char buffer": r'new (byte|char)\[',
"string.Format": r'string\.Format|String\.Format',
"IndexOfAny": r'\.IndexOfAny\(',
"ContainsKey": r'\.ContainsKey\(',
"TryGetValue": r'\.TryGetValue\(',
"File.Exists": r'File\.Exists',
"AllDirectories": r'AllDirectories',
"GetTypes/Activator": r'\.GetTypes\(|Activator\.',
"plus-equals (type needs review)": r'\+=',
"static constructor": r'\bstatic \w+\(\)',
}
files = sorted(p for name in PROJECTS for p in (ROOT / "source" / name).rglob("*.cs") if not {"bin", "obj"}.intersection(p.parts))
hits = {name: [] for name in RECIPES}
for p in files:
    for n, line in enumerate(p.read_text(encoding="utf-8-sig").splitlines(), 1):
        for name, expression in RECIPES.items():
            if re.search(expression, line):
                hits[name].append(f"{p.relative_to(ROOT)}:{n}: {line.strip()}")
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--hits", action="store_true")
args = parser.parse_args()
print(json.dumps({"files": len(files), "projects": PROJECTS, "count_unit": "matching source lines, including comments; not confirmed issues", "counts": {k: len(v) for k,v in hits.items()}, **({"hits": hits} if args.hits else {})}, indent=2))
