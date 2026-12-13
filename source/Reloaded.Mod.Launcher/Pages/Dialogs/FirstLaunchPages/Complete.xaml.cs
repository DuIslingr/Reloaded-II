namespace Reloaded.Mod.Launcher.Pages.Dialogs.FirstLaunchPages;

/// <summary>
/// Interaction logic for Complete.xaml
/// </summary>
public partial class Complete : ReloadedPage
{
    public CompleteViewModel ViewModel { get; set; } = Lib.IoC.Get<CompleteViewModel>();

    public Complete()
    {
        InitializeComponent();
    }

    private void OK_Click(object sender, RoutedEventArgs e) => ViewModel.Close();

    private void Documents_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ViewModel.OpenDocumentation();
    }

    private void UserGuide_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ViewModel.OpenUserGuide();
    }

    // The links are panels, so give keyboard users the same activation as a click.
    private void Documents_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)) return;
        ViewModel.OpenDocumentation();
        e.Handled = true;
    }

    private void UserGuide_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)) return;
        ViewModel.OpenUserGuide();
        e.Handled = true;
    }

    private void Previous_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.GoToPreviousPage();
    }
}