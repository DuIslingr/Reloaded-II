using System.Text.RegularExpressions;

namespace Reloaded.Mod.Loader.IO.Utility;

/// <summary>
/// Names of the temporary folders used while a mod is installed or replaced inside the mods folder.
/// They sit next to the mod (so the final swap is a rename) and can be left behind if an install is interrupted
/// or a backup can't be fully deleted. Mod discovery ignores them, so an old or partial copy is never loaded.
/// </summary>
public static class ModInstallFolders
{
    // ".<mod folder>.installing-<random>" / ".<mod folder>.old-<random>", where <random> comes from Path.GetRandomFileName().
    private static readonly Regex TemporaryFolderName = new(@"^\..+\.(installing|old)-[a-z0-9]{8}\.[a-z0-9]{3}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Gets a new name for the folder the new copy of a mod is moved into before it replaces <paramref name="modFolderName"/>.
    /// </summary>
    public static string GetStagingFolderName(string modFolderName) => $".{modFolderName}.installing-{Path.GetRandomFileName()}";

    /// <summary>
    /// Gets a new name for the folder the old copy of <paramref name="modFolderName"/> is kept in while it is replaced.
    /// </summary>
    public static string GetBackupFolderName(string modFolderName) => $".{modFolderName}.old-{Path.GetRandomFileName()}";

    /// <summary>
    /// True if <paramref name="folderName"/> is a name made by <see cref="GetStagingFolderName"/> or <see cref="GetBackupFolderName"/>.
    /// </summary>
    public static bool IsTemporaryFolderName(string folderName) => TemporaryFolderName.IsMatch(folderName);

    /// <summary>
    /// True if <paramref name="path"/> is inside one of these temporary folders below <paramref name="modsDirectory"/>.
    /// </summary>
    /// <param name="modsDirectory">The mods folder.</param>
    /// <param name="path">A path inside the mods folder, e.g. of a mod's config file.</param>
    public static bool IsInTemporaryFolder(string modsDirectory, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
            return false;

        var relative = Path.GetRelativePath(modsDirectory, directory);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (IsTemporaryFolderName(segment))
                return true;
        }

        return false;
    }
}
