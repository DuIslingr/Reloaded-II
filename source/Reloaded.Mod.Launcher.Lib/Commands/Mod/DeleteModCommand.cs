namespace Reloaded.Mod.Launcher.Lib.Commands.Mod;

/// <summary>Confirms and removes installed mods, then cleans every application's references.</summary>
public class DeleteModCommand : WithCanExecuteChanged, ICommand
{
    private readonly Func<IEnumerable<PathTuple<ModConfig>>> _selection;
    private static int _running;

    /// <inheritdoc />
    public DeleteModCommand(PathTuple<ModConfig>? modTuple)
        : this(() => modTuple == null ? Array.Empty<PathTuple<ModConfig>>() : new[] { modTuple }) { }

    /// <summary>Creates a command that snapshots a frontend's current selection when invoked.</summary>
    internal DeleteModCommand(Func<IEnumerable<PathTuple<ModConfig>>> selection) => _selection = selection;

    /// <inheritdoc />
    public bool CanExecute(object? parameter) => Volatile.Read(ref _running) == 0 && _selection().Any();

    /// <inheritdoc />
    public async void Execute(object? parameter)
    {
        try { await ExecuteAsync(parameter is true); }
        catch (Exception error) { Errors.HandleException(error); }
    }

    /// <summary>Runs deletion. Permanent removal must be explicitly requested and confirmed.</summary>
    public async Task ExecuteAsync(bool permanently = false)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        try
        {
            var mods = IoC.Get<ModConfigService>();
            var apps = IoC.Get<ApplicationConfigService>();
            var selection = _selection().ToArray();
            if (selection.Length == 0) return;
            var plan = ModDeletion.Prepare(selection, mods.GetSnapshot(), apps.GetSnapshot(), IoC.Get<LoaderConfig>().GetModConfigDirectory());
            var mode = permanently ? "Permanently delete" : "Move to the Recycle Bin / Trash";
            var message = mode + ":\n\n" + string.Join("\n", plan.Mods.Select(m => $"{m.Name} ({m.Id})\n{m.Directory}"));
            if (plan.Warnings.Length > 0)
                message += "\n\nEnabled dependent mods in your games will stop working:\n" + string.Join("\n", plan.Warnings);
            message += permanently ? "\n\nThis cannot be undone." : "\n\nSeparate user settings folders are kept. Application enabled/sort lists will be cleaned.";
            if (!Actions.DisplayMessagebox.Invoke(Resources.DeleteModDialogTitle.Get(), message,
                new Actions.DisplayMessageBoxParams { Type = Actions.MessageBoxType.OkCancel, StartupLocation = Actions.WindowStartupLocation.CenterScreen })) return;

            var result = await ModDeletion.RemoveAsync(plan, permanently);
            // Watchers may have refreshed catalogs while folders moved; take the latest app snapshot.
            var cleanupErrors = await ModDeletion.CleanupAsync(apps.GetSnapshot(), result.RemovedIds);
            await Task.Run(() => { mods.ForceRefresh(); apps.ForceRefresh(); });
            var errors = result.Errors.Concat(cleanupErrors).ToArray();
            if (errors.Length > 0) throw new AggregateException("Some mod removal or application cleanup operations failed.", errors);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            RaiseCanExecute(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
