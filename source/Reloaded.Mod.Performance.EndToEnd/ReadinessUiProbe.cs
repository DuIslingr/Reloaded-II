using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Reloaded.Mod.Launcher.Lib.Utility;
using Reloaded.Mod.Launcher.Pages.Dialogs;

internal static class ReadinessUiProbe
{
    internal sealed record Result(bool Rendered, bool NoticeObserved, bool Succeeded);
    internal static Result Run(ApplicationLauncher launcher, string root, bool cancel, IProgress<LoaderInitializationProgress> observer)
    {
        Exception? error = null;
        Result? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (var source in new[] {
                    "pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml",
                    "pack://application:,,,/HandyControl;component/Themes/Theme.xaml",
                    "pack://application:,,,/Reloaded.WPF;component/Resources.xaml",
                    "pack://siteoforigin:,,,/Theme/Default/R-II/Root.xaml",
                    "pack://siteoforigin:,,,/Assets/Languages/en-GB.xaml",
                    "pack://siteoforigin:,,,/Theme/Default/R-II/Settings.xaml",
                    "pack://siteoforigin:,,,/Theme/Default/R-II/Window_Settings.xaml",
                    "pack://siteoforigin:,,,/Theme/Default/R-II/ThirdParty/HandyControl.xaml" })
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(source, UriKind.Absolute) });
                var rendered = false;
                var notice = false;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (_, _) =>
                {
                    var dialog = app.Windows.OfType<LoaderInitializationDialog>().FirstOrDefault();
                    if (dialog == null || !dialog.IsVisible) return;
                    rendered |= dialog.ActualWidth > 0 && dialog.ActualHeight > 0;
                    if (dialog.Title != (string)app.FindResource("LoaderStillLoadingTitle") || notice) return;
                    notice = true;
                    dialog.UpdateLayout();
                    var dpi = VisualTreeHelper.GetDpi(dialog);
                    var image = new RenderTargetBitmap((int)(dialog.ActualWidth * dpi.DpiScaleX),
                        (int)(dialog.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                    image.Render(dialog);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var output = File.Create(Path.Combine(root, "loader-progress.png"))) encoder.Save(output);
                    if (cancel) dialog.Close(); // The normal close/cancel path; no private-method invocation.
                };
                timer.Start();
                var succeeded = LoaderInitializationDialog.Run((token, progress) =>
                    launcher.Start(true, token, new ProgressSink(value => { observer.Report(value); progress.Report(value); })), true);
                timer.Stop();
                result = new Result(rendered, notice, succeeded);
                app.Shutdown();
            }
            catch (Exception e) { error = e; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(50))) throw new TimeoutException("Owned readiness UI did not complete.");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return result!;
    }
    private sealed class ProgressSink(Action<LoaderInitializationProgress> report) : IProgress<LoaderInitializationProgress>
    {
        public void Report(LoaderInitializationProgress value) => report(value);
    }
}
