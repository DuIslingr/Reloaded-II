namespace Reloaded.Mod.Loader.Update.Providers.NuGet;

/// <summary>
/// Provider which gives back a list of downloadable mods using NuGet.
/// </summary>
public class NuGetPackageProvider : IDownloadablePackageProvider
{
    private readonly INugetRepository _repository;
    private readonly string? _appId;
    private readonly bool _getExtraDataAsync;

    private List<IPackageSearchMetadata>? _itemsForThisAppId;

    /// <summary/>
    public NuGetPackageProvider(INugetRepository repository, string? appId = null, bool getExtraDataAsync = true)
    {
        _getExtraDataAsync = getExtraDataAsync;
        _repository = repository;
        _appId = appId;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<IDownloadablePackage>> SearchAsync(string text, int skip = 0, int take = 50, SearchOptions? options = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var searchResults = (await GetSearchResults(text, skip, take, token)).ToArray();
        token.ThrowIfCancellationRequested();
        var result = new List<IDownloadablePackage>();
        var tasks = new Task<WebDownloadablePackage>[searchResults.Length];

        for (var x = 0; x < searchResults.Length; x++)
            tasks[x] = WebDownloadablePackage.FromNuGetAsync(searchResults[x], _repository, true, true, _getExtraDataAsync, token);

        await Task.WhenAll(tasks);
        foreach (var task in tasks)
            result.Add(task.Result);

        return result;
    }

    private async Task<IEnumerable<IPackageSearchMetadata>> GetSearchResults(string text, int skip, int take, CancellationToken token)
    {
        // No App Filter
        if (string.IsNullOrEmpty(_appId))
            return await _repository.Search(text, false, skip, take, token);

        // Otherwise filter by app.
        _itemsForThisAppId ??= await GetItemsForThisAppIdAsync(token);

        // Filter app results manually.
        const StringComparison stringComparison = StringComparison.OrdinalIgnoreCase;
        var result = new List<IPackageSearchMetadata>();
        var matchesToSkip = skip;

        foreach (var package in _itemsForThisAppId)
        {
            var name = !string.IsNullOrEmpty(package.Title) ? package.Title : package.Identity.Id;
            
            // Filter in name. Skip counts matching packages, not all packages for the app.
            if (!name.Contains(text, stringComparison))
                continue;

            if (matchesToSkip > 0)
            {
                matchesToSkip--;
                continue;
            }

            result.Add(package);

            // Check if we have enough.
            if (result.Count >= take)
                return result;
        }

        return result;
    }

    private async Task<List<IPackageSearchMetadata>> GetItemsForThisAppIdAsync(CancellationToken token)
    {
        // We are making an assumption that the server can search by tag.
        // This is true for our BaGet server and NuGet Gallery, however is not a guarantee.
        // On unsupported servers, this will probably return empty, which is acceptable.

        const int maxTake  = 1000;
        var allResults     = new List<IPackageSearchMetadata>();
        
        int currentSkip = 0;
        bool hasMoreItems;
        do
        {
            token.ThrowIfCancellationRequested();
            var result = (await _repository.Search(_appId!, false, currentSkip, maxTake, token)).ToArray();
            token.ThrowIfCancellationRequested();

            // Add items whose tags include the app ID. A page can contain no such items
            // while later pages still do, so continue for as long as the server returns results.
            allResults.AddRange(result.Where(x => WebDownloadablePackage.SplitNuGetTags(x.Tags)?.Contains(_appId!, StringComparer.OrdinalIgnoreCase) == true));
            hasMoreItems = result.Length > 0;
            
            // Next Page
            currentSkip += maxTake;
        } 
        while (hasMoreItems);

        return allResults;
    }
}
