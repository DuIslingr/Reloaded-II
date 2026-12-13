namespace Reloaded.Mod.Launcher.Pages.Dialogs;

/// <summary>
/// Interaction logic for AddAppHashMismatchDialog.xaml
/// </summary>
public partial class AddAppHashMismatchDialog : ReloadedWindow
{
    public new AddAppHashMismatchDialogViewModel ViewModel { get; set; }

    public AddAppHashMismatchDialog(AddAppHashMismatchDialogViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
    }

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        this.Close();
    }
}