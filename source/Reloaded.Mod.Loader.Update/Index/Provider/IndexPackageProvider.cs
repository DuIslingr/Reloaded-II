namespace Reloaded.Mod.Loader.Update.Index.Provider;

/// <summary>
/// Package provider that returns results from package lists contained in indexes.
/// </summary>
public struct IndexPackageProvider : IDownloadablePackageProvider
{
    private readonly PackageList _packageList;

    /// <summary>
    /// Creates a package provider that uses the saved index for searching mods.
    /// </summary>
    public IndexPackageProvider(PackageList packageList) => _packageList = packageList;

    /// <inheritdoc />
    public Task<IEnumerable<IDownloadablePackage>> SearchAsync(string text, int skip = 0, int take = 50, SearchOptions? options = null, CancellationToken token = default)
    {
        const StringComparison stringComparison = StringComparison.OrdinalIgnoreCase;
        options ??= new SearchOptions();

        // Match, then sort the whole match list, then page it; so that skip counts matches
        // and sorting is applied across all results rather than only the current page.
        var result = _packageList.Packages
            .Where(package => package.Name.Contains(text, stringComparison))
            .Cast<IDownloadablePackage>()
            .ApplyFilters(options.Sort, options.SortDescending)
            .Skip(skip)
            .Take(take)
            .ToList();

        return Task.FromResult<IEnumerable<IDownloadablePackage>>(result);
    }
}