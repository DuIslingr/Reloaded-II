using FileMode = System.IO.FileMode;
using IOEx = Reloaded.Mod.Loader.IO.Utility.IOEx;

namespace Reloaded.Mod.Launcher.Lib.Utility;

internal static class StartupWrites
{
    internal static bool SetStringValueIfChanged(RegistryKey root, string path, string name, string value)
    {
        using var existing = root.OpenSubKey(path);
        if (existing != null && existing.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string text &&
            string.Equals(text, value, StringComparison.Ordinal) && existing.GetValueKind(name) == RegistryValueKind.String)
            return false;
        using var writable = root.CreateSubKey(path, true);
        writable.SetValue(name, value, RegistryValueKind.String);
        return true;
    }

    internal static async Task<bool> SaveLoaderConfigIfChangedAsync(LoaderConfig config, string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        LoaderConfig? persisted = null;
        try
        {
            await using var input = await IOEx.OpenFileAsync(path, FileMode.Open, FileAccess.Read, token).ConfigureAwait(false);
            // Compare persisted values before SanitizeConfig migrates feeds/directories in memory.
            var info = IConfig<LoaderConfig>.GetJsonTypeInfoHelper(out _);
            persisted = await JsonSerializer.DeserializeAsync(input, info, token).ConfigureAwait(false)
                ?? throw new JsonException("The configuration was null.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException error) { throw new JsonException($"Failed to read configuration '{path}': {error.Message}", error); }
        token.ThrowIfCancellationRequested();
        if (persisted != null)
        {
            // The sole ignored/runtime-only property must not force a disk rewrite.
            persisted.UsePortableMode = config.UsePortableMode;
            if (persisted.Equals(config)) return false;
        }
        await IConfig<LoaderConfig>.ToPathAsync(config, path, token).ConfigureAwait(false);
        return true;
    }
}
