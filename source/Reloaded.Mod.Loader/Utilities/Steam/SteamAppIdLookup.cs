using Indieteur.SAMAPI;
using Indieteur.VDFAPI;
using System.Globalization;

namespace Reloaded.Mod.Loader.Utilities.Steam;

/// <summary>Resolve an installed game's ID without scanning every Steam library when its local manifest suffices.</summary>
internal sealed class SteamAppIdLookup
{
    private readonly string _applicationFolder;
    private readonly string _appIdHint;
    private readonly Func<IEnumerable<SteamApp>> _scan;
    private readonly object _gate = new();
    private int? _resolved;

    internal SteamAppIdLookup(string applicationFolder, string appIdHint, Func<IEnumerable<SteamApp>> scan = null)
    {
        _applicationFolder = Path.GetFullPath(applicationFolder);
        _appIdHint = appIdHint;
        _scan = scan ?? (() => new SteamAppsManager().SteamApps);
    }

    internal int? Find()
    {
        lock (_gate)
        {
            if (_resolved.HasValue) return _resolved;
            var nearby = TryNearbyManifest();
            if (nearby.HasValue) return _resolved = nearby;
            foreach (var app in _scan())
                if (app.AppID > 0 && ContainsDirectory(app.InstallDir, _applicationFolder))
                    return _resolved = app.AppID;
            // Steam may become available later; unsuccessful lookups are not cached.
            return null;
        }
    }

    private int? TryNearbyManifest()
    {
        if (!int.TryParse(_appIdHint, NumberStyles.None, CultureInfo.InvariantCulture, out var hint) || hint <= 0)
            return null;
        try
        {
            var game = new DirectoryInfo(_applicationFolder);
            while (game.Parent != null)
            {
                var common = game.Parent;
                var steamApps = common.Parent;
                if (common.Name.Equals("common", StringComparison.OrdinalIgnoreCase) &&
                    steamApps?.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var manifest = Path.Combine(steamApps.FullName, $"appmanifest_{hint}.acf");
                    using var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (stream.Length > 1024 * 1024) return null;
                    using var reader = new StreamReader(stream);
                    var chars = new char[(int)stream.Length + 1];
                    var count = reader.ReadBlock(chars, 0, chars.Length);
                    if (count == chars.Length || !reader.EndOfStream) return null;
                    var app = new SteamApp(new VDFData(new string(chars, 0, count), false), steamApps.Parent.FullName);
                    // The environment is only a hint: validate both manifest identity and
                    // the exact enclosing game directory, not a substring or stale appid.txt.
                    return app.AppID == hint && app.InstallDirName.Equals(game.Name, StringComparison.OrdinalIgnoreCase) ? hint : null;
                }
                game = common;
            }
        }
        catch (Exception) { /* A missing, changing or unsupported manifest uses the established scan. */ }
        return null;
    }

    private static bool ContainsDirectory(string root, string path)
    {
        var normalized = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(normalized + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
