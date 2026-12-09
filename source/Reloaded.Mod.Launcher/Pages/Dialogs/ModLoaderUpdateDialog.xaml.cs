using System.Threading;
using WindowViewModel = Reloaded.WPF.Theme.Default.WindowViewModel;

namespace Reloaded.Mod.Launcher.Pages.Dialogs;

/// <summary>
/// Interaction logic for FirstLaunch.xaml
/// </summary>
public partial class ModLoaderUpdateDialog : ReloadedWindow
{
    private readonly CancellationTokenSource _releaseInfoCancellation = new();
    private bool _releaseInfoStarted;
    public new ModLoaderUpdateDialogViewModel ViewModel { get; set; }
        
    public ModLoaderUpdateDialog(ModLoaderUpdateDialogViewModel viewmodel)
    {
        ViewModel = viewmodel;
        InitializeComponent();
        var model = (WindowViewModel) this.DataContext;
        model.MinimizeButtonVisibility = Visibility.Collapsed;
        model.MaximizeButtonVisibility = Visibility.Collapsed;
        Loaded += LoadReleaseInfo;
        Closed += (_, _) =>
        {
            _releaseInfoStarted = true;
            _releaseInfoCancellation.Cancel();
            _releaseInfoCancellation.Dispose();
        };
    }

    private async void LoadReleaseInfo(object sender, RoutedEventArgs e)
    {
        if (_releaseInfoStarted) return;
        _releaseInfoStarted = true;
        try { await ViewModel.LoadReleaseInfoAsync(_releaseInfoCancellation.Token); }
        catch (OperationCanceledException) { }
    }

    private void ViewChangelogClick(object sender, RoutedEventArgs e) => ViewModel.ViewChangelog();

    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        try { await ViewModel.Update(); }
        catch (Exception error) { Errors.HandleException(error); }
    }

    private void OpenHyperlink(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => ProcessExtensions.OpenFileWithDefaultProgram(e.Parameter.ToString()!);
}
