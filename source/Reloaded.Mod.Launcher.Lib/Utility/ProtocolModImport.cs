namespace Reloaded.Mod.Launcher.Lib.Utility;

internal static class ProtocolModImport
{
    internal static async Task<bool> DownloadAndResolveAsync(IDownloadablePackage package, LoaderConfig config,
        Func<DownloadPackageViewModel, bool> showDownload, Func<CancellationToken, Task> resolve, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var model = new DownloadPackageViewModel(package, config);
        var state = new DownloadPackageViewModel.PackageDownloadState();
        var download = model.StartDownloadAsync(state);
        using var cancel = token.Register(() => model.DownloadToken.Cancel());
        try
        {
            showDownload(model);
            try { await download; }
            catch (OperationCanceledException) when (model.DownloadToken.IsCancellationRequested && !token.IsCancellationRequested) { return false; }
            token.ThrowIfCancellationRequested();
            if (state.DownloadTasks.Any(task => string.IsNullOrEmpty(task.Result))) return false;
            await resolve(token);
            token.ThrowIfCancellationRequested();
            return true;
        }
        finally
        {
            model.DownloadToken.Cancel();
            try { await download.ConfigureAwait(false); } catch { /* Observe cleanup without replacing the original error. */ }
            cancel.Dispose();
            model.DownloadToken.Dispose();
        }
    }
}
