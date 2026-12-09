using Reloaded.Mod.Installer.DependencyInstaller;
using Reloaded.Mod.Installer.DependencyInstaller.IO;
using Environment = System.Environment;
using Version = Reloaded.Mod.Launcher.Lib.Utility.Version;

namespace Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog;

/// <summary>
/// ViewModel for the dialog that allows the user to update the Mod Loader.
/// </summary>
public class ModLoaderUpdateDialogViewModel : ObservableObject
{
    /// <summary>
    /// Current progress. Range 0 - 100.
    /// </summary>
    public double Progress { get; set; }

    /// <summary>
    /// The current Mod Loader verison.
    /// </summary>
    public string CurrentVersion { get; set; }

    /// <summary>
    /// The version the mod loader will be updated to.
    /// </summary>
    public string NewVersion { get; set; }

    /// <summary>
    /// Contains the release changelog.
    /// </summary>
    public string ReleaseText { get; set; } = Resources.UpdateLoaderChangelogUnavailable?.Get() ?? "";

    /// <summary>
    /// URL to the individual release.
    /// </summary>
    public string? ReleaseUrl { get; set; }

    /// <summary>
    /// True if an update can be started;
    /// </summary>
    public bool CanStartUpdate { get; set; } = true;

    private UpdateManager<Empty> _manager;
    private NuGetVersion _targetVersion;

    /// <inheritdoc />
    public ModLoaderUpdateDialogViewModel(UpdateManager<Empty> manager, NuGetVersion targetVersion)
    {
        _manager = manager;
        _targetVersion = targetVersion;

        CurrentVersion = Version.GetReleaseVersion()!.ToNormalizedString();
        NewVersion = _targetVersion.ToString();
    }

    private static readonly Lazy<GitHubClient> ReleaseClient = new(() =>
    {
        var client = new GitHubClient(new ProductHeaderValue("Reloaded-II"));
        client.SetRequestTimeout(TimeSpan.FromSeconds(10));
        return client;
    });

    /// <summary>Loads optional changelog data after the dialog is displayed; closing can cancel publication.</summary>
    public Task LoadReleaseInfoAsync(CancellationToken token = default) =>
        LoadReleaseInfoAsync(FetchReleaseInfoAsync, TimeSpan.FromSeconds(10), token);

    private async Task<ReleaseInfo?> FetchReleaseInfoAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var releases = await ReleaseClient.Value.Repository.Release.GetAll(Constants.GitRepositoryAccount, Constants.GitRepositoryName).ConfigureAwait(false);
        var release = releases.FirstOrDefault(x => x.TagName.Contains(_targetVersion.ToString()));
        return release == null ? null : new ReleaseInfo(release.HtmlUrl, release.Body);
    }

    internal async Task LoadReleaseInfoAsync(Func<CancellationToken, Task<ReleaseInfo?>> fetch, TimeSpan budget, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(budget);
        var cancellation = timeout.Token;
        // Observe late failures even when an underlying API cannot cancel its request.
        var request = Task.Run(async () =>
        {
            try { return await fetch(cancellation).ConfigureAwait(false); }
            catch (Exception) { return null; }
        });
        try
        {
            var info = await request.WaitAsync(cancellation).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (info == null) return;
            await ActionWrappers.ExecuteWithApplicationDispatcherTaskAsync(() =>
            {
                if (cancellation.IsCancellationRequested) return;
                ReleaseUrl = info.Value.Url;
                ReleaseText = info.Value.Text ?? ReleaseText;
            }).WaitAsync(cancellation).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { /* Optional release notes retain the fallback text. */ }
        finally { timeout.Cancel(); }
    }

    internal readonly record struct ReleaseInfo(string? Url, string? Text);

    /// <summary>
    /// Performs an update of the mod loader.
    /// </summary>
    public async Task Update()
    {
        if (!CanStartUpdate) return;
        CanStartUpdate = false;
        try
        {
            if (ApplicationInstanceTracker.GetAllProcesses(out var processes))
            {
                try
                {
                    ActionWrappers.ExecuteWithApplicationDispatcher(() =>
                    {
                        // Accumulate list of processes.
                        string allProcessString = $"\n{Resources.UpdateLoaderProcessList.Get()}:";
                        foreach (var process in processes)
                            allProcessString += $"\n({process.Id}) {process.ProcessName}";

                        Actions.DisplayMessagebox.Invoke(Resources.UpdateLoaderRunningTitle.Get(), Resources.UpdateLoaderRunningMessage.Get() + allProcessString, new Actions.DisplayMessageBoxParams()
                        {
                            StartupLocation = Actions.WindowStartupLocation.CenterScreen
                    });
                    });
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            else
            {
                _manager.OnApplySelfUpdate += OnApplySelfUpdate;
                await _manager.PrepareUpdateAsync(_targetVersion, new Progress<double>(d => { Progress = d * 100; }));
                // The updater's apply hook is synchronous. Run the handoff on a worker
                // so that waiting for prerequisite runtimes never occupies the UI thread.
                await Task.Run(() => _manager.StartUpdateAsync(_targetVersion, new OutOfProcessOptions() { Restart = true }, new UpdateOptions() { CleanupAfterUpdate = true }));
                Environment.Exit(0);
            }
        }
        finally
        {
            _manager.OnApplySelfUpdate -= OnApplySelfUpdate;
            CanStartUpdate = true;
        }
    }

    private void OnApplySelfUpdate(string newUpdateDir)
    {
        // Preserve the updater's ordering contract: apply cannot proceed until prerequisites
        // finish. Only the explanatory dialog is dispatched; the synchronous bridge is on
        // the StartUpdateAsync worker above, never around installation on the dispatcher.
        SelfUpdateRuntimePreparation.PrepareAsync(
            () => DependencyInstaller.GetMissingDependencies(newUpdateDir),
            () => Actions.DisplayMessagebox.Invoke(Resources.RuntimeUpdateRequiredTitle.Get(), Resources.RuntimeUpdateRequiredDescription.Get(),
                new Actions.DisplayMessageBoxParams { StartupLocation = Actions.WindowStartupLocation.CenterScreen }),
            (updates, folder) => DependencyInstaller.DownloadAndInstallRuntimesAsync(updates, folder, null, null))
            .GetAwaiter().GetResult();
    }

    /// <summary>
    /// Opens a page that displays the changelog for the current release.
    /// </summary>
    public void ViewChangelog()
    {
        var url = string.IsNullOrEmpty(ReleaseUrl) ? "https://github.com/Reloaded-Project/Reloaded-II/releases" : ReleaseUrl;
        ProcessExtensions.OpenFileWithDefaultProgram(url);
    }
}
