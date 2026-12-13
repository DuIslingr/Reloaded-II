namespace Reloaded.Mod.Loader.IO.Utility;

public static class IOEx
{
    private static readonly char[] InvalidFilePathChars = Path.GetInvalidPathChars().Union(Path.GetInvalidFileNameChars()).ToArray();

    /// <summary>
    /// Hard ceiling on recursion depth to prevent infinite loops via reparse point
    /// (junction/symlink) cycles, since the runtime follows reparse points without
    /// cycle detection. 256 is well above any legitimate mod directory depth.
    /// </summary>
    private const int MaxRecursionDepthCap = 256;

    /// <summary>
    /// Moves a directory from a given source path to a target path, overwriting all files.
    /// </summary>
    /// <param name="source">The source path.</param>
    /// <param name="target">The target path.</param>
    public static void MoveDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);

        // Get all files in source directory.
        var sourceFilePaths = Directory.EnumerateFiles(source);

        // Move them.
        foreach (var sourceFilePath in sourceFilePaths)
        {
            // Get destination file path
            var destFileName = Path.GetFileName(sourceFilePath);
            var destFilePath = Path.Combine(target, destFileName);
            MoveFile(sourceFilePath, destFilePath);
        }

        // Get all subdirectories in source directory.
        var sourceSubDirPaths = Directory.EnumerateDirectories(source);

        // Recursively move them.
        foreach (var sourceSubDirPath in sourceSubDirPaths)
        {
            var destSubDirName = Path.GetFileName(sourceSubDirPath);
            var destSubDirPath = Path.Combine(target, destSubDirName);
            MoveDirectory(sourceSubDirPath, destSubDirPath);
        }
    }

    // Bound retry waiting, not an individual OS filesystem call (e.g. an unresponsive network share).
    private const int SharingRetryBudgetMs = 1000;

    private static bool IsSharingViolation(IOException error) =>
        error.HResult == unchecked((int)0x80070020) || error.HResult == unchecked((int)0x80070021) ||
        (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && error.HResult == 11) ||
        (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && error.HResult == 35);

    private static int RetryDelay(Stopwatch elapsed, int attempt) =>
        Math.Min(Math.Max(0, SharingRetryBudgetMs - (int)elapsed.ElapsedMilliseconds), 16 << Math.Min(attempt, 3));

    /// <summary>Opens a file, retrying sharing/lock conflicts for at most one second. Other errors propagate immediately.</summary>
    public static FileStream OpenFile(string filePath, FileMode mode = FileMode.OpenOrCreate, FileAccess access = FileAccess.ReadWrite, CancellationToken token = default)
    {
        var elapsed = Stopwatch.StartNew();
        var attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return File.Open(filePath, mode, access); }
            catch (IOException error) when (IsSharingViolation(error))
            {
                var delay = RetryDelay(elapsed, attempt++);
                if (delay == 0) throw;
                if (token.CanBeCanceled)
                {
                    if (token.WaitHandle.WaitOne(delay)) token.ThrowIfCancellationRequested();
                }
                else Thread.Sleep(delay);
            }
        }
    }

    /// <summary>Opens a file with cancellable, bounded sharing/lock retries. Never returns null on cancellation.</summary>
    public static async Task<FileStream> OpenFileAsync(string filePath, FileMode mode = FileMode.OpenOrCreate, FileAccess access = FileAccess.ReadWrite, CancellationToken token = default)
    {
        var elapsed = Stopwatch.StartNew();
        var attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return File.Open(filePath, mode, access); }
            catch (IOException error) when (IsSharingViolation(error))
            {
                var delay = RetryDelay(elapsed, attempt++);
                if (delay == 0) throw;
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Attempts one open. Returns null only for a sharing/lock conflict; permanent errors propagate.</summary>
    public static FileStream TryOpenOrCreateFileStream(string filePath, FileMode mode = FileMode.OpenOrCreate, FileAccess access = FileAccess.ReadWrite)
    {
        try { return File.Open(filePath, mode, access); }
        catch (IOException error) when (IsSharingViolation(error)) { return null; }
    }

    /// <summary>Moves/replaces a file, retrying sharing/lock conflicts for at most one second.</summary>
    public static void MoveFile(string source, string destination, CancellationToken token = default)
    {
        var elapsed = Stopwatch.StartNew();
        var attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { File.Move(source, destination, true); return; }
            catch (IOException error) when (IsSharingViolation(error))
            {
                var delay = RetryDelay(elapsed, attempt++);
                if (delay == 0) throw;
                if (token.CanBeCanceled)
                {
                    if (token.WaitHandle.WaitOne(delay)) token.ThrowIfCancellationRequested();
                }
                else Thread.Sleep(delay);
            }
        }
    }

    /// <summary>Moves/replaces a file with cancellable, bounded sharing/lock retries.</summary>
    public static async Task MoveFileAsync(string source, string destination, CancellationToken token = default)
    {
        var elapsed = Stopwatch.StartNew();
        var attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { File.Move(source, destination, true); return; }
            catch (IOException error) when (IsSharingViolation(error))
            {
                var delay = RetryDelay(elapsed, attempt++);
                if (delay == 0) throw;
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Attempts one move. Returns false only for a sharing/lock conflict; permanent errors and cancellation propagate.</summary>
    public static bool TryMoveFile(string source, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try { File.Move(source, destination, true); return true; }
        catch (IOException error) when (IsSharingViolation(error)) { return false; }
    }

    /// <summary>Checks whether a file can be opened. Expected IO/access errors return false.</summary>
    public static bool CheckFileAccess(string filePath, FileMode mode = FileMode.Open, FileAccess access = FileAccess.ReadWrite)
    {
        try { using var stream = TryOpenOrCreateFileStream(filePath, mode, access); return stream != null; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Gets a list of all the files contained within a specific directory.
    /// </summary>
    /// <param name="directory">The absolute path of the directory from which to load all configurations from.</param>
    /// <param name="fileName">The name of the file to load. The filename can contain wildcards * but not regex.</param>
    /// <param name="maxDepth">Maximum depth (inclusive) to search in with 1 indicating only current directory.</param>
    /// <param name="minDepth">Minimum depth (inclusive) to search in with 1 indicating current directory.</param>
    /// <param name="recurseOnFound">Continues to search in subdirectories even if <see cref="fileName"/> is found.</param>
    public static List<string> GetFilesEx(string directory, string fileName, int maxDepth = 1, int minDepth = 1, bool recurseOnFound = true)
        => GetFilesEx(directory, fileName, maxDepth, minDepth, recurseOnFound, default);

    /// <summary>Enumerates configuration paths with cancellation between directory queries and entries.</summary>
    public static List<string> GetFilesEx(string directory, string fileName, int maxDepth, int minDepth, bool recurseOnFound, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        maxDepth = Math.Min(maxDepth, MaxRecursionDepthCap);
        var files = new List<string>();

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            GetFilesExDirectories_Generic(directory, fileName, maxDepth, minDepth, 0, files, recurseOnFound, token);
        else
            GetFilesExDirectories_Windows(directory, fileName, maxDepth, minDepth, 0, files, recurseOnFound, token);

        token.ThrowIfCancellationRequested();
        return files;
    }

    /// <summary>
    /// Gets all files in a given directory, accelerated for Windows platform.
    /// </summary>
    /// <param name="path">The path to get files from.</param>
    /// <param name="fileName">Pattern to search.</param>
    public static string[] GetFilesInDirectory(string path, string fileName)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return Directory.GetFiles(path, fileName, SearchOption.TopDirectoryOnly);

#pragma warning disable CA1416 // Validate platform compatibility
        var files = new List<NtQueryDirectoryFileSearcher.FileInformation>();
        var directories = new List<NtQueryDirectoryFileSearcher.DirectoryInformation>();

        if (!NtQueryDirectoryFileSearcher.TryGetDirectoryContents(path, files, directories))
            return Directory.GetFiles(path, fileName, SearchOption.TopDirectoryOnly);

        var filePaths = new List<string>(files.Count);
        foreach (var file in files)
        {
            if (file.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                filePaths.Add(Path.Combine(file.DirectoryPath, file.FileName));
        }
#pragma warning restore CA1416
        return filePaths.ToArray();
    }

    /// <summary>
    /// Removes invalid file name characters, including directory separators, from the given text.
    /// The result can still be empty, "." or "..": use <see cref="GetChildFolderPath"/> to build a folder path from it.
    /// </summary>
    public static string ForceValidFilePath(string text)
    {
        foreach (char c in InvalidFilePathChars)
            text = text.Replace(c.ToString(), "");

        return text;
    }

    /// <summary>
    /// Builds the path of a folder named after <paramref name="name"/> (for example a mod ID) inside <paramref name="parentFolder"/>.
    /// Invalid characters are removed as in <see cref="ForceValidFilePath"/>; the result is guaranteed to be a direct child of the parent.
    /// </summary>
    /// <param name="parentFolder">The folder that must contain the result.</param>
    /// <param name="name">The untrusted name, e.g. a mod ID read from a downloaded config.</param>
    /// <returns><c>Path.Combine(parentFolder, sanitizedName)</c>.</returns>
    /// <exception cref="ArgumentException">The name is empty, consists only of dots/spaces (e.g. "." or ".."), or resolves anywhere other than directly inside <paramref name="parentFolder"/>.</exception>
    public static string GetChildFolderPath(string parentFolder, string name)
    {
        if (!TryGetChildFolderPath(parentFolder, name, out var result))
            throw new ArgumentException($"'{name}' cannot be used as a folder name inside '{parentFolder}'.", nameof(name));

        return result;
    }

    /// <summary>
    /// Non-throwing version of <see cref="GetChildFolderPath"/>.
    /// </summary>
    public static bool TryGetChildFolderPath(string parentFolder, string name, out string result)
    {
        result = string.Empty;
        var folderName = ForceValidFilePath(name ?? string.Empty);

        // Windows drops trailing dots and spaces, so e.g. ". ." or "..." would also resolve to the parent.
        if (folderName.Trim(' ', '.').Length == 0 || Path.IsPathRooted(folderName))
            return false;

        var combined = Path.Combine(parentFolder, folderName);
        try
        {
            var parentFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parentFolder));
            var childFull = Path.GetFullPath(combined);
            var comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (Path.GetFileName(childFull).Length == 0 || !string.Equals(Path.GetDirectoryName(childFull), parentFull, comparison))
                return false;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        result = combined;
        return true;
    }

    /// <summary>
    /// Tries to delete a directory, if possible.
    /// </summary>
    public static void TryDeleteDirectory(string path, bool recursive = true)
    {
        try { Directory.Delete(path, recursive); }
        catch (Exception) { /* Ignored */ }
    }

    /// <summary>
    /// Tries to delete a file, if possible.
    /// </summary>
    public static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception) { /* Ignored */ }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetFilesExDirectories_Windows(string directory, string fileName, int maxDepth, int minDepth, int currentDepth, List<string> files, bool recurseOnFound, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
#pragma warning disable CA1416 // Validate platform compatibility
        var listFileInfo = new List<NtQueryDirectoryFileSearcher.FileInformation>();
        var listDirInfo = new List<NtQueryDirectoryFileSearcher.DirectoryInformation>();
        GetFilesExDirectories_Windows_Internal(directory, fileName, maxDepth, minDepth, currentDepth, files, listFileInfo, listDirInfo, recurseOnFound, token);
#pragma warning restore CA1416 // Validate platform compatibility
    }

    [SupportedOSPlatform("windows5.1.2600")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetFilesExDirectories_Windows_Internal(string directory, string fileName, int maxDepth,
        int minDepth, int currentDepth, List<string> files,
        List<NtQueryDirectoryFileSearcher.FileInformation> fileInfoBuffer,
        List<NtQueryDirectoryFileSearcher.DirectoryInformation> dirInfoBuffer, bool recurseOnFound, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var stopSearch = false;
        fileInfoBuffer.Clear();
        dirInfoBuffer.Clear();
        
        // We always need to query because we need directories.
        NtQueryDirectoryFileSearcher.TryGetDirectoryContents(directory, fileInfoBuffer, dirInfoBuffer);
        if (currentDepth >= minDepth - 1 && currentDepth < maxDepth)
        {
            foreach (var fileInfo in fileInfoBuffer)
            {
                token.ThrowIfCancellationRequested();
                if (fileInfo.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                {
                    stopSearch = !recurseOnFound;
                    files.Add(Path.Combine(fileInfo.DirectoryPath, fileInfo.FileName));
                }
            }
        }

        if (currentDepth + 1 >= maxDepth || stopSearch)
            return;

        foreach (var subdir in dirInfoBuffer.ToArray())
            GetFilesExDirectories_Windows_Internal(subdir.FullPath, fileName, maxDepth, minDepth, currentDepth + 1, files, fileInfoBuffer, dirInfoBuffer, recurseOnFound, token);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static void GetFilesExDirectories_Generic(string directory, string fileName, int maxDepth, int minDepth, int currentDepth, List<string> files, bool recurseOnFound, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var stopSearch = false;
        if (currentDepth >= minDepth - 1 && currentDepth < maxDepth)
        {
            var foundFiles = GetFilesInDirectory(directory, fileName);
            stopSearch = foundFiles.Length > 0 && !recurseOnFound;
            files.AddRange(foundFiles);
        }

        if (currentDepth + 1 >= maxDepth || stopSearch) 
            return;

        foreach (var subdir in Directory.GetDirectories(directory))
            GetFilesExDirectories_Generic(subdir, fileName, maxDepth, minDepth, currentDepth + 1, files, recurseOnFound, token);
    }
}