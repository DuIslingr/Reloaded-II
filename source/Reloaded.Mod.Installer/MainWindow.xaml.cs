using Reloaded.Mod.Installer.Lib;

namespace Reloaded.Mod.Installer;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : GlowWindow
{
    public MainWindowViewModel ViewModel { get; set; }

    public Task? InstallTask { get; set; }

    public MainWindow()
    {
        ViewModel = new MainWindowViewModel();
        InitializeComponent();
    }
    
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var installTask = ViewModel.InstallReloadedAsync(Cli.Cli.Settings);
        InstallTask = installTask;
        var installed = await installTask.ConfigureAwait(false);
        Application.Current.Dispatcher.Invoke(() =>
        {
            Application.Current.Shutdown(installed ? 0 : 1);
        });
    }

    private async void OnClosing(object sender, CancelEventArgs e)
    {
        ViewModel.CancellationToken.Cancel();
        if (InstallTask != null)
            await InstallTask;
    }
}