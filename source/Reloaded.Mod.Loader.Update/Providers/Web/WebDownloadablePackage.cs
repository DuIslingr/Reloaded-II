using NuGet.Protocol;
using Polly;
using IOEx = Reloaded.Mod.Loader.IO.Utility.IOEx;

namespace Reloaded.Mod.Loader.Update.Providers.Web;

/// <summary>
/// Can be used to create a downloadable package using a web URL.
/// </summary>
public class WebDownloadablePackage : IDownloadablePackage, IDownloadablePackageGetDownloadUrl
{
#pragma warning disable CS0067 // Event never used
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067 // Event never used

    /// <inheritdoc />
    public string Name { get; set; } = "Unknown Package Name";

    /// <inheritdoc />
    public string Source { get; set; } = "Web URL";

    /// <inheritdoc />
    public string? Id { get; set; } = null;

    /// <inheritdoc />
    public string? Authors { get; set; } = null!;

    /// <inheritdoc />
    public Submitter? Submitter { get; set; }

    /// <inheritdoc />
    public string? Description { get; set; } 

    /// <inheritdoc />
    public NuGetVersion? Version { get; set; }

    /// <summary>
    /// Size of the file to be downloaded.
    /// </summary>
    public long? FileSize { get; set; }

    /// <inheritdoc />
    public string? MarkdownReadme { get; set; }

    /// <summary>
    /// Not natively supported. Can be added by external sources.
    /// </summary>
    public DownloadableImage[]? Images { get; set; }

    /// <inheritdoc />
    public Uri? ProjectUri { get; set; } = null;

    /// <inheritdoc />
    public long? LikeCount { get; set; } = null;

    /// <inheritdoc />
    public long? ViewCount { get; set; } = null;

    /// <inheritdoc />
    public long? DownloadCount { get; set; } = null;

    /// <inheritdoc />
    public DateTime? Published { get; set; } = null!;

    /// <inheritdoc />
    public string? Changelog { get; set; } = null!;

    /// <inheritdoc />
    public string[]? Tags { get; set; }

    private Uri _url;
    private Task? _nameAndSizeTask;

    /// <summary>
    /// Internal use only.
    /// </summary>
    private WebDownloadablePackage()
    {
        _url = null!;
    }

    /// <summary>
    /// Creates a downloadable package given a web URL.
    /// </summary>
    /// <param name="url">URL that can be used to download the package.</param>
    /// <param name="guessNameAndSize">Guesses the file name and size of the downloadable item.</param>
    public WebDownloadablePackage(Uri url, bool guessNameAndSize)
    {
        _url = url;
#pragma warning disable CS4014
        if (guessNameAndSize)
        {
            Name = GuessFileNameFromUri(url) ?? Name;
            _nameAndSizeTask = GetNameAndSize(url);
        }
#pragma warning restore CS4014
    }

    /// <inheritdoc />
    public async Task<string> DownloadAsync(string packageFolder, IProgress<double>? progress, CancellationToken token = default)
    {
        using var tempDownloadDirectory = new TemporaryFolderAllocation();
        using var tempExtractDirectory = new TemporaryFolderAllocation();
        var tempFilePath = Path.Combine(tempDownloadDirectory.FolderPath, Path.GetRandomFileName());
        var progressSlicer = new ProgressSlicer(progress);

        // Wait for size guess, needed for progress reporting. Stop waiting if cancelled.
        if (_nameAndSizeTask != null)
        {
            await Task.WhenAny(_nameAndSizeTask, Task.Delay(Timeout.Infinite, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        // Start the modification download.
        using var httpClient = new HttpClient();
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(HttpEx.ApplicationUserAgent);
        var downloadProgress = progressSlicer.Slice(0.9);

        await DownloadArchiveAsync(httpClient, tempFilePath, downloadProgress, token).ConfigureAwait(false);

        if (token.IsCancellationRequested)
            return string.Empty;
        
        /* Extract to Temp Directory */
        var archiveExtractor = new SevenZipSharpExtractor();
        var extractProgress = progressSlicer.Slice(0.1);
        await archiveExtractor.ExtractPackageAsync(tempFilePath, tempExtractDirectory.FolderPath, extractProgress, token);

        // Use the real mod name.
        Name = TryGetModNameFromFolder(tempExtractDirectory.FolderPath, token) ?? Name;

        /* Get name of package. */
        return await CopyPackagesFromExtractFolderToTargetDir(packageFolder, tempExtractDirectory.FolderPath, token);
    }

    // Client errors (e.g. 404) are not retried, except request timeouts and rate limits.
    private static readonly IAsyncPolicy DownloadRetryPolicy = Policy
        .Handle<HttpRequestException>(e => e.StatusCode == null || (int)e.StatusCode >= 500 || e.StatusCode == HttpStatusCode.TooManyRequests || e.StatusCode == HttpStatusCode.RequestTimeout)
        .Or<IOException>()
        .WaitAndRetryAsync(4, attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)));

    internal Task DownloadArchiveAsync(HttpClient client, string outputPath, IProgress<double>? progress,
        CancellationToken token = default, IAsyncPolicy? retryPolicy = null) =>
        (retryPolicy ?? DownloadRetryPolicy).ExecuteAsync(async cancellation =>
        {
            // Each attempt is a complete replacement, including when the previous body was longer.
            await using var fileStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var response = await client.GetAsync(_url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (length is > 0)
                FileSize = length;

            await using var archiveStream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            await archiveStream.CopyToAsyncEx(fileStream, 262144, progress, Math.Max(FileSize.GetValueOrDefault(1), 1), cancellation).ConfigureAwait(false);
        }, token);

    /// <summary>
    /// Gets the display name of the mod(s) inside an extracted package folder.
    /// </summary>
    /// <returns>Comma separated mod names, or null if none were found.</returns>
    public static string? TryGetModNameFromFolder(string extractFolder, CancellationToken token)
    {
        try
        {
            var configs = ConfigReader<ModConfig>.ReadConfigurations(extractFolder, ModConfig.ConfigFileName, token, int.MaxValue, 0);
            var names = configs.Select(x => x.Config.ModName).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            return names.Length > 0 ? string.Join(", ", names) : null;
        }
        catch (Exception) { return null; }
    }

    /// <inheritdoc />
    public ValueTask<string?> GetDownloadUrlAsync() => ValueTask.FromResult(_url.ToString())!;

    /// <summary>
    /// Finds all mods in <paramref name="tempExtractDir"/> and copies them to appropriate subfolders in <paramref name="packageFolder"/>.
    /// </summary>
    /// <returns>Path to last folder copied.</returns>
    /// <exception cref="ArgumentException">A mod ID can't be used as a folder name directly inside <paramref name="packageFolder"/>. Nothing is installed in that case.</exception>
    public async static Task<string> CopyPackagesFromExtractFolderToTargetDir(string packageFolder, string tempExtractDir, CancellationToken token)
    {
        var configs = ConfigReader<ModConfig>.ReadConfigurations(tempExtractDir, ModConfig.ConfigFileName, token, int.MaxValue, 0);

        // The IDs come from the downloaded archive: check all of them before changing anything in the mods folder.
        var moves = new List<(string Source, string Target)>(configs.Count);
        foreach (var config in configs)
            moves.Add((Path.GetDirectoryName(config.Path)!, IOEx.GetChildFolderPath(packageFolder, config.Config.ModId)));

        var returnResult = "";
        foreach (var (source, target) in moves)
        {
            ReplaceDirectory(source, target);
            returnResult = target;
        }

        return returnResult;
    }

    /// <summary>
    /// Moves <paramref name="source"/> to <paramref name="target"/>, replacing any folder already there.
    /// The new files are first moved next to the target, and the old folder is only removed once the new one is in place;
    /// if anything fails the old folder is put back (or, if even that fails, left next to the target with a ".reloaded-old-" name).
    /// </summary>
    internal static void ReplaceDirectory(string source, string target)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(target))!;
        Directory.CreateDirectory(parent);

        // Same folder as the target, so the swap below is a rename on one volume.
        // Mod discovery ignores both folders, so a leftover copy is never loaded in place of the real mod.
        var staging = Path.Combine(parent, ModInstallFolders.GetStagingFolderName());
        var backup = Path.Combine(parent, ModInstallFolders.GetBackupFolderName());
        var movedOld = false;
        var replaced = false;
        try
        {
            IOEx.MoveDirectory(source, staging);
            if (Directory.Exists(target))
            {
                Directory.Move(target, backup);
                movedOld = true;
            }

            Directory.Move(staging, target);
            replaced = true;
        }
        catch
        {
            if (movedOld && !Directory.Exists(target))
            {
                try { Directory.Move(backup, target); movedOld = false; }
                catch (Exception) { /* Keep the backup; the original error is more useful. */ }
            }

            throw;
        }
        finally
        {
            IOEx.TryDeleteDirectory(staging);
            if (replaced && movedOld)
                IOEx.TryDeleteDirectory(backup);
        }
    }

    private async Task GetNameAndSize(Uri url)
    {
        // Obtain the name and size of the file via HEAD (headers only, no body download).
        try
        {
            // Request headers. Redirects are followed.
            using var httpClient = new HttpClient() { Timeout = TimeSpan.FromSeconds(30) };
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(HttpEx.ApplicationUserAgent);
            using var request  = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return;

            // Name from Content-Disposition.
            // GameBanana doesn't send one: mmdl/<id> redirects to files.gamebanana.com/mods/<name>,
            // then to a filecache server. So fall back to the name in the final URL.
            var disposition = response.Content.Headers.ContentDisposition;
            var name = disposition?.FileNameStar ?? disposition?.FileName;
            if (!string.IsNullOrWhiteSpace(name))
                Name = name.Trim('"');
            else if (response.RequestMessage?.RequestUri != null)
                Name = GuessFileNameFromUri(response.RequestMessage.RequestUri) ?? Name;

            // Size.
            var length = response.Content.Headers.ContentLength;
            if (length is > 0)
                FileSize = length;
        }
        catch (Exception) { /* ignored */ }
    }

    private static string? GuessFileNameFromUri(Uri uri)
    {
        try
        {
            var fileName = Uri.UnescapeDataString(Path.GetFileName(uri.LocalPath));
            return string.IsNullOrWhiteSpace(fileName) || !Path.HasExtension(fileName) ? null : fileName;
        }
        catch (Exception) { return null; }
    }

    #region NuGet

    /// <summary>
    /// Creates a web downloadable package from a NuGet source.
    /// </summary>
    /// <param name="pkg">The search result.</param>
    /// <param name="repository">The NuGet repository to use.</param>
    /// <param name="getReadme">If true, tries to pull readme from the server.</param>
    /// <param name="getReleaseNotes">If true, tries to pull release notes from the server.</param>
    /// <param name="getExtraDataAsync">Gets the publish time, size, release notes and readme without blocking.</param>
    public static Task<WebDownloadablePackage> FromNuGetAsync(IPackageSearchMetadata pkg,
        INugetRepository repository, bool getReadme = false, bool getReleaseNotes = false, bool getExtraDataAsync = false)
        => FromNuGetAsync(pkg, repository, getReadme, getReleaseNotes, getExtraDataAsync, CancellationToken.None);

    internal static async Task<WebDownloadablePackage> FromNuGetAsync(IPackageSearchMetadata pkg,
        INugetRepository repository, bool getReadme, bool getReleaseNotes, bool getExtraDataAsync, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new WebDownloadablePackage()
        {
            Name = !string.IsNullOrEmpty(pkg.Title) ? pkg.Title : pkg.Identity.Id,
            Source = repository.FriendlyName,
            Id = pkg.Identity.Id,
            Authors = pkg.Authors,
            Submitter = new Submitter() { UserName = pkg.Authors },
            Description = pkg.Description,
            Version = pkg.Identity.Version,
            ProjectUri = pkg.ProjectUrl,
            DownloadCount = pkg.DownloadCount,
            Tags = SplitNuGetTags(pkg.Tags)
        };

        var resolver = GetNuGetUpdateResolver(pkg, repository);
        result._url = new Uri((await WithNuGetMetadataLimitAsync(
            async () => await resolver.GetDownloadUrlAsync(pkg.Identity.Version, new ReleaseMetadataVerificationInfo(), token).ConfigureAwait(false), token))!);
        
        var extraDataTask = InitNuGetAsyncData(result, pkg, repository, resolver, getReadme, getReleaseNotes, token);
        if (!getExtraDataAsync)
            await extraDataTask;
        else
            _ = ObserveOptionalNuGetMetadataAsync(extraDataTask);

        if (pkg.IconUrl != null)
            result.Images = new[] { new DownloadableImage() { Uri = pkg.IconUrl } };

        return result;
    }

    private static readonly char[] NuGetTagSeparators = { ';', ',', ' ', '\t', '\r', '\n' };

    /// <summary>
    /// Splits a NuGet tag string into individual tags.
    /// NuGet.Protocol joins tag arrays from JSON feeds with ", " and nuspec tags are space separated,
    /// so all of these separators have to be accepted.
    /// </summary>
    internal static string[]? SplitNuGetTags(string? tags) => tags?.Split(NuGetTagSeparators, StringSplitOptions.RemoveEmptyEntries);

    [SuppressMessage("ReSharper", "AsyncVoidLambda")]
    private static async Task InitNuGetAsyncData(WebDownloadablePackage package, IPackageSearchMetadata pkg,
        INugetRepository repository, NuGetUpdateResolver updateResolver, bool getReadme, bool getReleaseNotes, CancellationToken token)
    {
        bool canGetReadme = getReadme && pkg.ReadmeUrl != null;

        var tasks = new Task[2 + Convert.ToInt32(canGetReadme) + Convert.ToInt32(getReleaseNotes)];
        int currentTask = 0;

        tasks[currentTask++] = Task.Run(SetPublishedAsync, token);
        tasks[currentTask++] = Task.Run(SetSizeAsync, token);
        if (canGetReadme)
            tasks[currentTask++] = Task.Run(SetReadmeAsync, token);

        if (getReleaseNotes)
            tasks[currentTask++] = Task.Run(SetChangelogAsync, token);

        await Task.WhenAll(tasks).ConfigureAwait(false);

        async Task SetPublishedAsync() => package.Published = await WithNuGetMetadataLimitAsync(
            () => InitNuGetPublishedAsync(pkg, repository, token).AsTask(), token).ConfigureAwait(false);
        async Task SetSizeAsync() => package.FileSize = await WithNuGetMetadataLimitAsync(
            () => InitNuGetFileSizeAsync(updateResolver, pkg, token), token).ConfigureAwait(false);
        async Task SetReadmeAsync() => package.MarkdownReadme = await WithNuGetMetadataLimitAsync(
            () => SharedHttpClient.CachedAndCompressed.GetStringAsync(pkg.ReadmeUrl, token), token).ConfigureAwait(false);
        async Task SetChangelogAsync() => package.Changelog = await WithNuGetMetadataLimitAsync(
            () => InitNuGetReleaseNotes(pkg, repository, token), token).ConfigureAwait(false);
    }

    // Shared by all fallback providers, including metadata that continues after results are displayed.
    private static readonly SemaphoreSlim NuGetMetadataRequests = new(4);

    private static async Task<T> WithNuGetMetadataLimitAsync<T>(Func<Task<T>> operation, CancellationToken token)
    {
        await NuGetMetadataRequests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            var result = await operation().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally { NuGetMetadataRequests.Release(); }
    }

    private static async Task ObserveOptionalNuGetMetadataAsync(Task metadata)
    {
        try { await metadata.ConfigureAwait(false); }
        catch (Exception) { /* Optional display metadata must not become an unobserved background exception. */ }
    }
    
    private static async Task<string?> InitNuGetReleaseNotes(IPackageSearchMetadata packageSearchMetadata,
        INugetRepository repository, CancellationToken token)
    {
        var reader = await repository.DownloadNuspecReaderAsync(packageSearchMetadata.Identity, token);
        return reader?.GetReleaseNotes();
    }

    private static async Task<long> InitNuGetFileSizeAsync(NuGetUpdateResolver resolver, IPackageSearchMetadata res, CancellationToken token)
    {
        return await resolver.GetDownloadFileSizeAsync(res.Identity.Version, new ReleaseMetadataVerificationInfo(), token);
    }

    private static async ValueTask<DateTime?> InitNuGetPublishedAsync(IPackageSearchMetadata pkg, INugetRepository repository, CancellationToken token)
    {
        var details = await repository.GetPackageDetails(pkg.Identity, token);
        if (details != null)
            return details.Published.GetValueOrDefault().UtcDateTime;

        return null;
    }

    private static NuGetUpdateResolver GetNuGetUpdateResolver(IPackageSearchMetadata pkg, INugetRepository repository)
    {
        Sewer56.Update.Resolvers.NuGet.Utilities.NugetRepository GetRepositoryFromKey(ICacheEntry entry) => new((string)entry.Key);

        var newRepo = ItemCache<Sewer56.Update.Resolvers.NuGet.Utilities.NugetRepository>.GetOrCreateKey(repository.SourceUrl, GetRepositoryFromKey);
        var resolverSettings = new NuGetUpdateResolverSettings(pkg.Identity.Id, newRepo);
        return new NuGetUpdateResolver(resolverSettings, new CommonPackageResolverSettings() { });
    }
    #endregion
}
