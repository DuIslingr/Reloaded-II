namespace Reloaded.Mod.Loader.Update.Providers;

/// <summary>
/// Dependency resolver that combines multiple sources to resolve a single package.
/// </summary>
public class AggregateDependencyResolver : IDependencyResolver
{
    private IDependencyResolver[] _resolvers;

    /// <summary/>
    public AggregateDependencyResolver(IDependencyResolver[] resolvers)
    {
        _resolvers = resolvers;
    }

    /// <inheritdoc />
    public async Task<ModDependencyResolveResult> ResolveAsync(string packageId, Dictionary<string, object>? pluginData = null, CancellationToken token = default)
    {
        // Run parallel resolve operations
        var tasks = new Task<ModDependencyResolveResult>[_resolvers.Length];
        for (var x = 0; x < _resolvers.Length; x++)
            tasks[x] = _resolvers[x].ResolveAsync(packageId, pluginData, token);

        await Task.WhenAll(tasks);

        // Merge results, keeping the newest version of each package, the errors of every resolver,
        // and only the IDs that no resolver found.
        return ModDependencyResolveResult.Combine(tasks.Select(x => x.Result));
    }
}