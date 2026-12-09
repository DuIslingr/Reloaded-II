namespace Reloaded.Mod.Loader.Update.Index.Utility;

/// <summary>
/// Utility class for making web requests.
/// </summary>
public static class Web
{
    private static readonly object DownloadsLock = new();
    private static readonly Dictionary<Uri, Task<byte[]>> Downloads = new();

    /// <summary>
    /// Downloads an item from given URL and deserializes it.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="uri">The URL to download item from.</param>
    /// <returns>The downloaded contents.</returns>
    public static async Task<T?> DownloadAndDeserialize<T>(Uri uri)
    {
        if (uri.IsFile)
        {
            using var stream = new FileStream(uri.LocalPath, FileMode.Open);
            return JsonSerializer.Deserialize<T>(Compression.DecompressToMemory(stream).Span, Serializer.Options);
        }

        // Share only in-flight bytes. Each caller gets its own mutable deserialized model;
        // completed downloads retain the existing HTTP cache's freshness policy.
        var bytes = await GetRemoteBytesAsync(uri);
        return JsonSerializer.Deserialize<T>(bytes, Serializer.Options);
    }

    private static Task<byte[]> GetRemoteBytesAsync(Uri uri)
    {
        TaskCompletionSource<byte[]> completion;
        lock (DownloadsLock)
        {
            if (Downloads.TryGetValue(uri, out var existing)) return existing;
            completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            Downloads.Add(uri, completion.Task);
        }
        _ = DownloadRemoteAsync(uri, completion);
        return completion.Task;
    }

    private static async Task DownloadRemoteAsync(Uri uri, TaskCompletionSource<byte[]> completion)
    {
        try
        {
            using var stream = await SharedHttpClient.Cached.GetStreamAsync(uri).ConfigureAwait(false);
            var bytes = Compression.DecompressToMemory(stream).ToArray();
            // Remove before publishing completion so a subsequent call can refresh or retry.
            lock (DownloadsLock) Downloads.Remove(uri);
            completion.SetResult(bytes);
        }
        catch (Exception error)
        {
            lock (DownloadsLock) Downloads.Remove(uri);
            completion.SetException(error);
        }
    }
}
