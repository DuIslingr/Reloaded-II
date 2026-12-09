using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Runtime startup hook observes the real launcher without changing its startup implementation.
public static class StartupHook
{
    private static readonly object Gate = new();
    private static string Output = "";
    private static DateTime Started;
    public static void Initialize()
    {
        Output = Environment.GetEnvironmentVariable("RELOADED_PERF_UI_OUTPUT") ?? "";
        if (Output.Length == 0) return;
        Directory.CreateDirectory(Output);
        using var process = Process.GetCurrentProcess();
        Started = process.StartTime.ToUniversalTime();
        Log("startupHook", new { pid = Environment.ProcessId });
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled", e.ExceptionObject.ToString());
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Page), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnPageLoaded));
    }
    private static void OnLoaded(object sender, RoutedEventArgs _)
    {
        if (sender is not Window window) return;
        var name = window.GetType().FullName ?? "";
        Log("windowLoaded", new { name, window.Title });
        window.ContentRendered += (_, _) =>
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            Log("contentRendered", new { name, window.Title, window.ActualWidth, window.ActualHeight,
                dpiX=dpi.PixelsPerInchX, dpiY=dpi.PixelsPerInchY });
            Capture(window, name.Contains("MainWindow") ? "first-paint.png" : "dialog.png");
            if (name.EndsWith(".MissingCoreDependencyDialog") &&
                Environment.GetEnvironmentVariable("RELOADED_PERF_UI_DISMISS_PREREQUISITES") == "1")
            {
                // Acknowledge the warning using its normal close action; never install anything.
                Log("prerequisiteWarningDismissed", new { name });
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, window.Close);
            }
        };
        if (!name.EndsWith(".MainWindow")) return;
        var model = window.GetType().GetProperty("RealViewModel")?.GetValue(window);
        if (model is not INotifyPropertyChanged notifying) return;
        notifying.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != "CurrentPage") return;
            var page = model.GetType().GetProperty("CurrentPage")?.GetValue(model)?.ToString();
            Log("pageChanged", new { page });
            if (page != "Base") return;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                Log("basePageRequestedContextIdle", new { page });
            });
        };
    }
    private static void OnPageLoaded(object sender, RoutedEventArgs _)
    {
        if (sender is not FrameworkElement page || page.GetType().FullName != "Reloaded.Mod.Launcher.Pages.BasePage") return;
        Log("basePageLoaded", new { page.ActualWidth, page.ActualHeight });
        var finished = page.GetType().GetEvent("AnimateInFinished");
        if (finished == null) { Log("probeError", "BasePage.AnimateInFinished event missing"); return; }
        Action callback = () =>
        {
            Log("basePageAnimationFinished", new { page.IsVisible, page.Opacity });
            page.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                Log("basePageReady", new { page.IsVisible, page.Opacity, page.ActualWidth, page.ActualHeight });
                var window = Window.GetWindow(page);
                if (window != null) Capture(window, "main-page.png");
            });
        };
        finished.AddEventHandler(page, Delegate.CreateDelegate(finished.EventHandlerType!, callback.Target, callback.Method));
    }
    private static void Log(string kind, object? value)
    {
        lock (Gate)
            File.AppendAllText(Path.Combine(Output, "events.jsonl"), JsonSerializer.Serialize(new {
                kind, processMs=(DateTime.UtcNow-Started).TotalMilliseconds, value })+"\n");
    }
    private static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("RELOADED_PERF_UI_CAPTURE") != "1") return;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            var image = new RenderTargetBitmap(Math.Max(1,(int)(window.ActualWidth*dpi.DpiScaleX)),
                Math.Max(1,(int)(window.ActualHeight*dpi.DpiScaleY)), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(Output,name));
            encoder.Save(stream);
        }
        catch (Exception ex) { Log("captureError", ex.Message); }
    }
}
