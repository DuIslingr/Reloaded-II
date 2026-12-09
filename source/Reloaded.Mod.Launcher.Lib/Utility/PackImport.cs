using System.Net.Http;
using Reloaded.Mod.Installer.DependencyInstaller.IO;
using FileMode = System.IO.FileMode;

namespace Reloaded.Mod.Launcher.Lib.Utility;

internal static class PackImport
{
    internal static async Task<bool> DownloadAndOpenAsync(Uri url, LoaderConfig config, HttpClient client,
        Func<DownloadPackageViewModel, bool> showDownload, Action<Stream> openPack, TimeSpan budget, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var temporary = new TemporaryFolderAllocation();
        var path = Path.Combine(temporary.FolderPath, "download.r2pack");
        var package = new PackDownloadPackage(url, path, client, budget);
        var model = new DownloadPackageViewModel(package, config);
        var download = model.StartDownloadAsync();
        using var cancel = token.Register(() => model.DownloadToken.Cancel());
        try
        {
            showDownload(model);
            try { await download; }
            catch (OperationCanceledException) when (model.DownloadToken.IsCancellationRequested && !token.IsCancellationRequested) { return false; }
            token.ThrowIfCancellationRequested();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            openPack(file); // Reader/preview lifetime is nested inside the owned file lifetime.
            return true;
        }
        finally
        {
            model.DownloadToken.Cancel();
            try { await download.ConfigureAwait(false); } catch { /* Preserve the original error; observe worker cleanup. */ }
            cancel.Dispose();
            model.DownloadToken.Dispose();
        }
    }
}
