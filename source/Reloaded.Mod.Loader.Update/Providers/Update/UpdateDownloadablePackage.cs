using Polly;
using IPackageResolver = Sewer56.Update.Interfaces.IPackageResolver;

namespace Reloaded.Mod.Loader.Update.Providers.Update;

/// <summary>
/// Represents a downloadable package that is powered internally by <see cref="Sewer56.Update"/>
/// </summary>
public class UpdateDownloadablePackage : IDownloadablePackage
{
    /// <summary>
    /// The package resolver tied to this package.
    /// </summary>
    public IPackageResolver PackageResolver { get; private set; }

    private Task _initialiseTask;

    /// <summary>
    /// Completes once the package's version (and size, if available) has been fetched; faults if that failed,
    /// e.g. because the package has no versions.
    /// </summary>
    internal Task InitialiseTask => _initialiseTask;

    /// <summary/>
    public UpdateDownloadablePackage(IPackageResolver packageResolver)
    {
        PackageResolver = packageResolver;
        _initialiseTask = GetPackageDetailsAsync();
    }

    /// <inheritdoc />
    public string Name
    {
        // Resolvers only know the mod ID before download.
        get => _name ?? Id ?? "Unknown Package";
        set => _name = value;
    }

    private string? _name;

    /// <inheritdoc />
    public string Source { get; internal set; } = null!;

    /// <inheritdoc />
    public string? Id { get; set; }

    /// <inheritdoc />
    public string? Authors { get; set; }

    /// <inheritdoc />
    public Submitter? Submitter { get; set; }

    /// <inheritdoc />
    public string? Description { get; set; }

    /// <inheritdoc />
    public NuGetVersion? Version { get; internal set; }

    /// <inheritdoc />
    public long? FileSize { get; internal set; }

    /// <inheritdoc />
    public string? MarkdownReadme { get; } = null!;

    /// <summary>
    /// Unsupported.
    /// </summary>
    public DownloadableImage[]? Images { get; set; } = null;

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
    public string? Changelog { get; }

    /// <inheritdoc />
    public string[]? Tags { get; set; }

    private async Task GetPackageDetailsAsync()
    {
        var versions      = await PackageResolver.GetPackageVersionsAsync();
        if (versions.Count <= 0)
            throw new InvalidOperationException("No downloadable versions found. The server may be down or rate limiting requests, try again later.");

        Version = versions[^1];
        if (PackageResolver is IPackageResolverDownloadSize hasDownloadSize)
            FileSize = await hasDownloadSize.GetDownloadFileSizeAsync(Version, new ReleaseMetadataVerificationInfo() { FolderPath = Path.GetTempPath() });

        Source = PackageResolver.GetType().Name;
    }

    /// <inheritdoc />
    public async Task<string> DownloadAsync(string packageFolder, IProgress<double>? progress, CancellationToken token = default)
    {
        // Wait for background sync operation. Redo it if it failed, e.g. rate limited.
        // It is shared, so only this caller's wait is cancelled.
        if (_initialiseTask.IsFaulted || _initialiseTask.IsCanceled)
            _initialiseTask = GetPackageDetailsAsync();

        await WaitAsync(_initialiseTask, token);

        using var tempDownloadDir = new TemporaryFolderAllocation();
        using var tempExtractDir  = new TemporaryFolderAllocation();
        var tempDownloadPath      = Path.Combine(tempDownloadDir.FolderPath, Path.GetRandomFileName());

        var progressSlicer = new ProgressSlicer(progress);
        var retryPolicy = Policy
            .Handle<Exception>(ex => !(ex is OperationCanceledException && token.IsCancellationRequested))
            .WaitAndRetryAsync(
                retryCount: 4,
                sleepDurationProvider: attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt))
            );
        
        // Download Package
        var downloadSlice = progressSlicer.Slice(0.9f);
        await retryPolicy.ExecuteAsync(async ct =>
        {
            await PackageResolver.DownloadPackageAsync(Version!, tempDownloadPath, new ReleaseMetadataVerificationInfo() { FolderPath = tempDownloadPath }, downloadSlice, ct);
        }, token);

        // Extract package.
        var extractSlice = progressSlicer.Slice(0.1f);
        var archiveExtractor = new SevenZipSharpExtractor();
        await archiveExtractor.ExtractPackageAsync(tempDownloadPath, tempExtractDir.FolderPath, extractSlice, token);

        // Use the real mod name.
        Name = WebDownloadablePackage.TryGetModNameFromFolder(tempExtractDir.FolderPath, token) ?? Name;

        // Copy all packages from download.
        return await WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(packageFolder, tempExtractDir.FolderPath, token);
    }

    /// <summary>
    /// Waits for a task that doesn't take a cancellation token, stopping the wait (not the task) on cancellation.
    /// </summary>
    internal static async Task WaitAsync(Task task, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!task.IsCompleted && token.CanBeCanceled)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetCanceled(token)))
                await (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false)).ConfigureAwait(false);
        }

        await task.ConfigureAwait(false);
    }

#pragma warning disable CS0067 // Event never used
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067 // Event never used
}