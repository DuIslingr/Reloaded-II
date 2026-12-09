namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>Owns the complete startup catalog; discovery runs off the UI, publication uses its explicit owner.</summary>
internal sealed class StartupConfigServices : IDisposable
{
    public ApplicationConfigService Applications { get; }
    public ModConfigService Mods { get; }
    public ModUserConfigService Users { get; }

    private StartupConfigServices(ApplicationConfigService applications, ModConfigService mods, ModUserConfigService users)
    { Applications = applications; Mods = mods; Users = users; }

    public static Task<StartupConfigServices> CreateAsync(LoaderConfig config, SynchronizationContext owner, CancellationToken token = default)
    {
        if (owner == null) throw new ArgumentNullException(nameof(owner));
        return Task.Run(() =>
        {
            ApplicationConfigService? applications = null;
            ModConfigService? mods = null;
            ModUserConfigService? users = null;
            try
            {
                token.ThrowIfCancellationRequested();
                applications = new ApplicationConfigService(config, owner);
                token.ThrowIfCancellationRequested();
                mods = new ModConfigService(config, owner);
                token.ThrowIfCancellationRequested();
                users = new ModUserConfigService(config, mods, owner);
                token.ThrowIfCancellationRequested();
                return new StartupConfigServices(applications, mods, users);
            }
            catch
            {
                users?.Dispose(); mods?.Dispose(); applications?.Dispose();
                throw;
            }
        }, token);
    }

    public void Dispose()
    { Users.Dispose(); Mods.Dispose(); Applications.Dispose(); }
}
