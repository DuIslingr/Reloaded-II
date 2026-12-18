namespace Reloaded.Mod.Installer;

internal class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Cli.Cli.TryRunCli(args, out var exitCode))
            return exitCode;

        var application = new App();
        application.InitializeComponent();
        return application.Run();
    }
}