namespace Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog;

/// <summary>
/// ViewModel responsible for selecting a mod to load from the Reloaded Process application page.
/// </summary>
public class LoadModSelectDialogViewModel
{
    /// <summary/>
    public ApplicationViewModel ApplicationViewModel { get; set; }

    /// <summary/>
    public ReloadedAppViewModel ReloadedAppViewModel { get; set; }

    /// <summary>
    /// The currently selected modification to be loaded.
    /// </summary>
    public PathTuple<ModConfig>? SelectedMod { get; set; }

    /// <summary/>
    public LoadModSelectDialogViewModel(ApplicationViewModel applicationViewModel, ReloadedAppViewModel reloadedAppViewModel)
    {
        ApplicationViewModel = applicationViewModel;
        ReloadedAppViewModel = reloadedAppViewModel;
    }

    /// <summary>
    /// Allows you to load an individual modification.
    /// </summary>
    public void LoadMod()
    {
        var client = ReloadedAppViewModel.Client;
        var modId = SelectedMod?.Config.ModId;
        if (client == null || modId == null)
            return;

        // The request runs in the background; report its failure rather than dropping it with the task.
        _ = Task.Run(async () =>
        {
            try { await client.LoadModAsync(modId); }
            catch (Exception ex) { ActionWrappers.ExecuteWithApplicationDispatcherAsync(() => Errors.HandleException(ex)); }
        });
    }
}