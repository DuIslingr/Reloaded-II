// Runs only in the owned diagnostic client snapshot, on the WPF dispatcher.
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using Reloaded.Mod.Launcher.Lib;
using Reloaded.Mod.Launcher.Lib.Models.ViewModel;
using Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.IO.Structs;
using Reloaded.Mod.Loader.Update.Index.Provider;
using Reloaded.Mod.Launcher.Pages.BaseSubpages;
using Reloaded.Mod.Launcher.Pages.Dialogs;

namespace Reloaded.Mod.Launcher;

internal static class ClientProfileAutomation
{
    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find<T>(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
    private static async Task Wait(Func<bool> ready, int seconds = 60)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            if (ClientResourceProfile.StopRequested) throw new OperationCanceledException("Request observation budget reached.");
            if (watch.Elapsed.TotalSeconds > seconds) throw new TimeoutException("Client stage exceeded its observation budget.");
            await Task.Delay(100);
        }
    }
    public static async void Run(MainWindow window)
    {
        DownloadPackagesViewModel? catalog = null;
        try
        {
            await Wait(() => Find<Pages.BasePage>(window) != null);
            ClientResourceProfile.Mark("startup-base-page-rendered");
            await Task.Delay(3000);
            if (System.Environment.GetEnvironmentVariable("RELOADED_PROFILE_LAYOUT_ONLY") == "1")
            {
                Find<Pages.BasePage>(window)!.ViewModel.Page = Lib.Models.Model.Pages.Page.SettingsPage;
                await Task.Delay(2000);
                window.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(window);
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
                    (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY),
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                var directory = Path.GetDirectoryName(System.Environment.GetEnvironmentVariable("RELOADED_CLIENT_PROFILE"))!;
                using (var output = File.Create(Path.Combine(directory, "settings.png"))) encoder.Save(output);
                var mode = new { kind = "window-layout", dpiX = dpi.PixelsPerInchX, dpiY = dpi.PixelsPerInchY,
                    width = window.ActualWidth, height = window.ActualHeight, bitmap.PixelWidth, bitmap.PixelHeight,
                    window.AllowsTransparency, window.WindowStyle };
                File.WriteAllText(Path.Combine(directory, "layout.json"), System.Text.Json.JsonSerializer.Serialize(mode));
                ClientResourceProfile.Write(mode);
                Application.Current.Shutdown(0);
                return;
            }
            Find<Pages.BasePage>(window)!.ViewModel.Page = Lib.Models.Model.Pages.Page.DownloadMods;
            await Wait(() => Find<DownloadPackagesPage>(window) != null);
            catalog = Find<DownloadPackagesPage>(window)!.ViewModel;
            await Wait(() => ClientResourceProfile.ActiveSearches == 0);
            if (ClientResourceProfile.TimedOutSearches != 0) throw new TimeoutException("The initial catalogue search did not complete.");
            ClientResourceProfile.Mark("initial-all-catalog-ready");
            await Task.Delay(2000);
            foreach (var game in new[] { 16951, 18557 })
            {
                ClientResourceProfile.Mark("browse-game-" + game);
                var name = game == 16951 ? "Persona 5 Royal" : "Persona 3 Reload";
                var provider = catalog.PackageProviders.OfType<Reloaded.Mod.Loader.Update.Providers.AggregatePackageProvider>()
                    .Single(p => p.FriendlyName.Equals(name, StringComparison.OrdinalIgnoreCase));
                catalog.CurrentPackageProvider = provider; // Same change notification as the source selector.
                await Wait(() => ClientResourceProfile.ActiveSearches == 0);
                // A cancelled search keeps the previous catalogue, which would be recorded as this provider's.
                if (ClientResourceProfile.TimedOutSearches != 0) throw new TimeoutException("The catalogue search for game " + game + " did not complete.");
                ClientResourceProfile.Write(new { kind = "catalog", game, count = catalog.SearchResult.Count });
                await Task.Delay(2000); // Render real cards/thumbnails.
                var mods = Lib.IoC.Get<Reloaded.Mod.Loader.IO.Services.ModConfigService>();
                var candidatesQuery = catalog.SearchResult.Where(p => !string.IsNullOrEmpty(p.Id) && p.FileSize is > 0 and < 8_000_000 && !mods.ItemsById.ContainsKey(p.Id));
                var largerSample = System.Environment.GetEnvironmentVariable("RELOADED_PROFILE_LARGER_SAMPLE") == "1";
                var candidates = (largerSample ? candidatesQuery.OrderByDescending(p => p.FileSize).Take(1)
                    : candidatesQuery.OrderBy(p => p.FileSize).Take(2)).ToArray();
                foreach (var package in candidates)
                {
                    if (ClientResourceProfile.StopRequested) throw new OperationCanceledException();
                    catalog.SelectedResult = package;
                    ClientResourceProfile.Write(new { kind = "package", game, package.Id, package.Name, declaredBytes = package.FileSize,
                        project = package.ProjectUri?.GetLeftPart(UriPartial.Path) });
                    // Open the same rendered preview page used by clicking a card.
                    typeof(DownloadPackagesPage).GetMethod("HandleCardSelect", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(Find<DownloadPackagesPage>(window), new object[] { package });
                    ClientResourceProfile.Mark("preview-" + package.Id);
                    await Task.Delay(2500);
                    if (System.Environment.GetEnvironmentVariable("RELOADED_PROFILE_PREVIEW_ONLY") == "1") continue;
                    var model = new DownloadPackageViewModel(package, Lib.IoC.Get<LoaderConfig>());
                    var state = new DownloadPackageViewModel.PackageDownloadState();
                    ClientResourceProfile.Mark("download-start-" + package.Id);
                    var download = model.StartDownloadAsync(state);
                    var watchdog = Task.Run(async () =>
                    {
                        var timer = Stopwatch.StartNew();
                        while (!download.IsCompleted && timer.Elapsed.TotalSeconds < 90 && !ClientResourceProfile.StopRequested) await Task.Delay(100);
                        if (!download.IsCompleted) model.DownloadToken.Cancel();
                    });
                    var dialog = new DownloadPackageDialog(model) { Owner = window };
                    dialog.ShowDialog();
                    await download;
                    await watchdog;
                    mods.ForceRefresh();
                    ClientResourceProfile.Write(new { kind = "download-complete", game, package.Id, model.Progress,
                        installedConfigs = state.DownloadTasks.SelectMany(t => Directory.EnumerateFiles(t.Result, "ModConfig.json", SearchOption.AllDirectories)).Count() });
                    await Task.Delay(2000);
                }
                if (candidates.Length == 0) ClientResourceProfile.Mark("no-small-new-package-" + game);
            }
            ClientResourceProfile.Mark("complete");
            await Task.Delay(3000);
            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            catalog?.CurrentSearchTokenSource.Cancel();
            ClientResourceProfile.Write(new { kind = "failure", type = error.GetType().FullName, stack = error.StackTrace });
            Application.Current.Shutdown(1);
        }
    }
}
