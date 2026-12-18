namespace Reloaded.Mod.Loader.Update.Utilities;

/// <summary>
/// Compresses arbitrary files using the brotli compression algorithm.
/// </summary>
public static class Compression
{
    /// <summary>
    /// Compresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to compress.</param>
    public static byte[] Compress(byte[] input)
    {
        using var inputStream = new MemoryStream(input);
        return Compress(inputStream);
    }

    /// <summary>
    /// Compresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to compress.</param>
    public static byte[] Compress(Stream input)
    {
        using var output = new MemoryStream();
        var compressor   = new BrotliStream(output, CompressionLevel.Optimal);
        input.CopyTo(compressor);
        compressor.Dispose();

        return output.ToArray();
    }

    /// <summary>
    /// Decompresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to decompress.</param>
    public static Memory<byte> Decompress(byte[] input)
    {
        using var inputStream = new MemoryStream(input);
        return DecompressToMemory(inputStream);
    }    
    
    /// <summary>
    /// Decompresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to decompress.</param>
    public static byte[] DecompressToArray(byte[] input)
    {
        using var inputStream = new MemoryStream(input);
        return DecompressToArray(inputStream);
    }

    /// <summary>
    /// Decompresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to decompress.</param>
    public static Memory<byte> DecompressToMemory(Stream input)
    {
        using var result = DecompressToStream(input);
        return result.GetBuffer().AsMemory(0, (int)result.Length);
    }

    /// <summary>
    /// Decompresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to decompress.</param>
    public static byte[] DecompressToArray(Stream input)
    {
        using var result = DecompressToStream(input);
        return result.ToArray();
    }

    /// <summary>
    /// Largest decompressed size accepted by the methods that don't take a limit (256 MiB).
    /// Data such as the package index comes from the network, and a small compressed payload can expand without bound.
    /// The full package index is around 11 MiB.
    /// </summary>
    public const long DefaultMaxDecompressedLength = 256 * 1024 * 1024;

    /// <summary>
    /// Decompresses a given stream of bytes.
    /// </summary>
    /// <param name="input">The data to decompress.</param>
    /// <returns>Stream with the decompressed data. Pointing to said data.</returns>
    /// <exception cref="InvalidDataException">The data is invalid or decompresses to more than <see cref="DefaultMaxDecompressedLength"/> bytes.</exception>
    public static MemoryStream DecompressToStream(Stream input) => DecompressToStream(input, DefaultMaxDecompressedLength);

    /// <summary>
    /// Decompresses a given stream of bytes, up to a maximum decompressed size.
    /// </summary>
    /// <param name="input">The data to decompress.</param>
    /// <param name="maxLength">Maximum number of decompressed bytes.</param>
    /// <returns>Stream with the decompressed data. Pointing to said data.</returns>
    /// <exception cref="InvalidDataException">The data is invalid or decompresses to more than <paramref name="maxLength"/> bytes.</exception>
    public static MemoryStream DecompressToStream(Stream input, long maxLength)
    {
        var decompressor = new BrotliStream(input, CompressionMode.Decompress);
        var output = new MemoryStream();
        var buffer = new byte[81920];
        try
        {
            int read;
            while ((read = decompressor.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > maxLength)
                    throw new InvalidDataException($"Decompressed data is larger than the limit of {maxLength} bytes.");

                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            decompressor.Dispose();
        }

        output.Position = 0;
        return output;
    }
}