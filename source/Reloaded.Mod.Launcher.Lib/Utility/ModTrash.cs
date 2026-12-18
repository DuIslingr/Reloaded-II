namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>Moves mod folders to the operating system trash without a permanent-delete fallback.</summary>
internal static class ModTrash
{
    internal static void Move(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            if (WindowsTrash.IsWine)
                throw new PlatformNotSupportedException("Moving mods to Trash is unavailable under Wine. Use your desktop file manager to move the folder to Trash, or explicitly choose permanent deletion.");
            WindowsTrash.Move(directory);
            return;
        }
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Trash is not supported on this platform.");
        var data = System.Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data) || !Path.IsPathFullyQualified(data))
            data = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local", "share");
        MoveToFreedesktopTrash(directory, Path.Combine(data, "Trash"));
    }

    internal static void MoveToFreedesktopTrash(string directory, string trash)
    {
        directory = Path.GetFullPath(directory);
        var files = Path.Combine(trash, "files");
        var info = Path.Combine(trash, "info");
        foreach (var folder in new[] { trash, files, info })
        {
            if (new DirectoryInfo(folder).LinkTarget != null)
                throw new IOException("Refusing a symbolic link in the trash path.");
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var name = GetTrashName(Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar)), Guid.NewGuid());
        var metadata = Path.Combine(info, name + ".trashinfo");
        var ownsMetadata = false;
        try
        {
            using (var stream = new FileStream(metadata, System.IO.FileMode.CreateNew, FileAccess.Write))
            {
                ownsMetadata = true;
                using var writer = new StreamWriter(stream);
                writer.Write("[Trash Info]\nPath=" + Uri.EscapeDataString(directory).Replace("%2F", "/") +
                    "\nDeletionDate=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "\n");
            }
            // Rename only. Cross-device failures leave the source intact; never fall back to erase.
            Directory.Move(directory, Path.Combine(files, name));
        }
        catch
        {
            if (ownsMetadata) File.Delete(metadata);
            throw;
        }
    }

    /// <summary>
    /// Builds '[folder]-[guid]', shortening the folder part so that '[name].trashinfo' stays within the
    /// 255-byte file name limit. The full original path is kept in the .trashinfo file.
    /// </summary>
    internal static string GetTrashName(string folderName, Guid id)
    {
        const int MaxFileNameBytes = 255;
        var suffix = "-" + id.ToString("N");
        var maxFolderBytes = MaxFileNameBytes - Encoding.UTF8.GetByteCount(suffix + ".trashinfo");
        var length = folderName.Length;
        while (Encoding.UTF8.GetByteCount(folderName.AsSpan(0, length)) > maxFolderBytes)
        {
            length--;
            if (length > 0 && char.IsHighSurrogate(folderName[length - 1]))
                length--; // Do not split a surrogate pair.
        }

        return folderName.Substring(0, length) + suffix;
    }
}
