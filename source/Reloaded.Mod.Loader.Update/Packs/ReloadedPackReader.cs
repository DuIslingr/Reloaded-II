namespace Reloaded.Mod.Loader.Update.Packs;

/// <summary>
/// Class that helps read Reloaded packages.
/// </summary>
public class ReloadedPackReader
{
    /// <summary>
    /// The configuration stored inside the pack.
    /// </summary>
    public ReloadedPack Pack { get; private set; } = null!;

    private ZipArchive _archive;
    
    /// <summary>
    /// Creates a reader with the purpose of reading the Reloaded pack package.
    /// </summary>
    /// <param name="stream">The stream containing the package (.r2pack) to be read.</param>
    public ReloadedPackReader(Stream stream)
    {
        _archive = new ZipArchive(stream, ZipArchiveMode.Read, true);
        var config = ExtractFile(Routes.Config);
        Pack = JsonSerializer.Deserialize<ReloadedPack>(config)!;
    }

    /// <summary>
    /// Gets the configuration behind the Reloaded pack.
    /// </summary>
    public ReloadedPack GetPack() => Pack;

    /// <summary>
    /// Retrieves an image from the Reloaded pack.
    /// </summary>
    /// <param name="fileName">Name of the image in the package.</param>
    /// <returns>Data for the image.</returns>
    public byte[] GetImage(string fileName) => ExtractFile(Routes.GetImagePath(fileName));

    /// <summary>
    /// Largest file that will be extracted from a pack (256 MiB). Packs only hold a config and preview images.
    /// </summary>
    public const long MaxFileLength = 256 * 1024 * 1024;

    /// <summary>
    /// Extracts a file with the given path from inside the archive.
    /// </summary>
    /// <param name="path">Path of the file to extract.</param>
    /// <returns>Data for the file, empty if file does not exist.</returns>
    /// <exception cref="InvalidDataException">The file is larger than <see cref="MaxFileLength"/>.</exception>
    public byte[] ExtractFile(string path)
    {
        var entry = _archive.GetEntry(path);
        if (entry == null)
            return Array.Empty<byte>();

        // The length in the archive header is only a hint: read what the entry really contains, up to the limit.
        if (entry.Length > MaxFileLength)
            throw new InvalidDataException($"'{path}' in the pack is larger than the limit of {MaxFileLength} bytes.");

        using var memStream = new MemoryStream((int)entry.Length);
        using var entryStream = entry.Open();
        var buffer = new byte[81920];
        int read;
        while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memStream.Length + read > MaxFileLength)
                throw new InvalidDataException($"'{path}' in the pack is larger than the limit of {MaxFileLength} bytes.");

            memStream.Write(buffer, 0, read);
        }

        return memStream.ToArray();
    }
}