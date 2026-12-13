namespace Reloaded.Mod.Loader.Update.Utilities;

/// <summary>
/// Provides reusable <see cref="HttpClient"/> instances.
/// </summary>
public static class SharedHttpClient
{
    private static HttpClient? _cachedAndCompressed;
    private static HttpClient? _cached;
    private static HttpClient? _uncachedAndCompressed;
    private static object? _syncLock;

    /// <summary>
    /// Client with support for caching and decompression.
    /// </summary>
    public static HttpClient CachedAndCompressed => GetOrCreate(ref _cachedAndCompressed, () =>
        AkavacheWebCacheStore.Instance.CreateClient(new HttpClientHandler()
        {
            AutomaticDecompression = DecompressionMethods.All
        }));

    /// <summary>
    /// Client with support for caching.
    /// </summary>
    public static HttpClient Cached => GetOrCreate(ref _cached, () => AkavacheWebCacheStore.Instance.CreateClient());

    /// <summary>
    /// Client with support for only decompression.
    /// </summary>
    public static HttpClient UncachedAndCompressed => GetOrCreate(ref _uncachedAndCompressed, () =>
        new HttpClient(new HttpClientHandler()
        {
            AutomaticDecompression = DecompressionMethods.All
        }));

    // Creates the client under a lock and only stores it once its User-Agent is set,
    // so concurrent first callers never get a client that is still being configured.
    private static HttpClient GetOrCreate(ref HttpClient? field, Func<HttpClient> create)
    {
        return LazyInitializer.EnsureInitialized(ref field, ref _syncLock, () =>
        {
            var client = create();
            client.DefaultRequestHeaders.UserAgent.ParseAdd(HttpEx.ApplicationUserAgent);
            return client;
        })!;
    }
}