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

    private void Documents_Click(object sender, RoutedEventArgs e) => ViewModel.OpenDocumentation();

    private void UserGuide_Click(object sender, RoutedEventArgs e) => ViewModel.OpenUserGuide();

    private void Previous_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.GoToPreviousPage();
    }
}