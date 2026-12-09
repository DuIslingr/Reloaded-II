using System.Reflection;
using System.Runtime.Loader;

namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>Inspects configurators without loading executable mod code.</summary>
internal static class ConfiguratorAvailability
{
    private static readonly SemaphoreSlim Workers = new(4);

    internal static async Task<bool> InspectAsync(Func<bool> inspect)
    {
        await Workers.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(inspect).ConfigureAwait(false); }
        catch { return false; }
        finally { Workers.Release(); }
    }

    internal static bool HasManagedConfigurator(string assemblyPath)
    {
        if (!File.Exists(assemblyPath))
            return false;

        using var context = new MetadataLoadContext(new Resolver(assemblyPath), "System.Private.CoreLib");
        var contract = context.LoadFromAssemblyPath(typeof(IConfiguratorV1).Assembly.Location)
            .GetType(typeof(IConfiguratorV1).FullName!)!;
        var assembly = context.LoadFromAssemblyPath(assemblyPath);
        foreach (var type in assembly.GetTypes())
        {
            try
            {
                if (!type.IsAbstract && !type.ContainsGenericParameters &&
                    contract.IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) != null)
                    return true;
            }
            catch (Exception e) when (e is FileNotFoundException or TypeLoadException or FileLoadException)
            {
                // An unrelated type can depend on a library unavailable to the launcher.
            }
        }

        return false;
    }

    private sealed class Resolver : MetadataAssemblyResolver
    {
        private readonly AssemblyDependencyResolver _dependencies;
        private readonly string _directory;
        private readonly PathAssemblyResolver _framework;

        internal Resolver(string assemblyPath)
        {
            _directory = Path.GetDirectoryName(assemblyPath)!;
            _dependencies = new AssemblyDependencyResolver(assemblyPath);
            _framework = new PathAssemblyResolver(((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        }

        public override Assembly? Resolve(MetadataLoadContext context, AssemblyName assemblyName)
        {
            // Match the runtime plugin loader's shared interface identity.
            if (assemblyName.Name == typeof(IConfiguratorV1).Assembly.GetName().Name)
                return context.LoadFromAssemblyPath(typeof(IConfiguratorV1).Assembly.Location);

            var path = _dependencies.ResolveAssemblyToPath(assemblyName);
            if (path != null)
                return context.LoadFromAssemblyPath(path);
            foreach (var directory in new[] { _directory, AppContext.BaseDirectory })
            {
                path = Path.Combine(directory, assemblyName.Name + ".dll");
                if (File.Exists(path))
                    return context.LoadFromAssemblyPath(path);
            }

            return _framework.Resolve(context, assemblyName);
        }
    }
}
