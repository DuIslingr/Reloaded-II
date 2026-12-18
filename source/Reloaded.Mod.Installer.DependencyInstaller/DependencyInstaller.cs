using System.Diagnostics;

namespace Reloaded.Mod.Installer.DependencyInstaller;

public static class DependencyInstaller
{
    /// <summary>
    /// Gets all URLs to missing runtime files.
    /// </summary>
    /// <param name="reloadedFolderPath">Folder path for an application, library will check every runtimeconfig.json inside this folder.</param>
    public static async Task<HashSet<MissingDependency>> GetMissingDependencies(string reloadedFolderPath)
    {
        var filesWithRuntimeConfigs = EnumerateRuntimeConfigs(reloadedFolderPath).ToArray();

        // Now that we have the runtime config files, get all missing deps from them.
        var urlSet = new HashSet<MissingDependency>();
        var dotNetCommandLineParams = new string[]
        {
            "/install",
            "/quiet",
            "/norestart"
        };

        // Get highest required version of each runtime
        var required = new Dictionary<(Architecture Arch, FrameworkName Name, int Major, int Minor), NuGetVersion>();
        foreach (var is64Bit in new[] { true, false })
        {
            var architecture = is64Bit ? Architecture.Amd64 : Architecture.x86;
            var finder = new FrameworkFinder(is64Bit);
            var resolver = new DependencyResolver(finder);
            foreach (var runtimeConfig in filesWithRuntimeConfigs)
            {
                var runtimeOptions = RuntimeOptions.FromFile(runtimeConfig);
                var result = resolver.Resolve(runtimeOptions);
                foreach (var missingDep in result.MissingDependencies)
                {
                    var version = missingDep.NuGetVersion;
                    var key = (architecture, missingDep.FrameworkName, version.Major, version.Minor);
                    if (!required.TryGetValue(key, out var existing) || version > existing)
                        required[key] = version;
                }
            }
        }

        // Filter out redundant .NET Runtime when .NET Desktop Runtime exists
        foreach (var appKey in required.Keys.Where(x => x.Name == FrameworkName.App).ToArray())
        {
            var desktopKey = (appKey.Arch, FrameworkName.WindowsDesktop, appKey.Major, appKey.Minor);
            if (!required.TryGetValue(desktopKey, out var desktopVersion))
                continue;

            if (required[appKey] > desktopVersion)
                required[desktopKey] = required[appKey];

            required.Remove(appKey);
        }

        // Fetch once per runtime in parallel
        var latestPatches = new Dictionary<(FrameworkName Name, int Major, int Minor), Task<NuGetVersion>>();
        foreach (var dependency in required)
        {
            var (_, frameworkName, major, minor) = dependency.Key;
            if (!latestPatches.ContainsKey((frameworkName, major, minor)))
                latestPatches[(frameworkName, major, minor)] = new FrameworkDownloader(dependency.Value, frameworkName).GetLatestPatchAsync();
        }

        foreach (var dependency in required)
        {
            var (architecture, frameworkName, major, minor) = dependency.Key;
            var version = await latestPatches[(frameworkName, major, minor)] ?? dependency.Value;
            var frameworkDownloader = new FrameworkDownloader(version, frameworkName);
            urlSet.Add(new MissingDependency()
            {
                FriendlyName = $".NET {version} {frameworkName} ({architecture})",
                Url = await frameworkDownloader.GetDownloadUrlAsync(architecture, Platform.Windows, Format.Executable, false),
                Parameters = dotNetCommandLineParams,
                NetFrameworkName = frameworkName,
                Version = version.ToString(),
                Architecture = architecture
            });
        }

        // Also check for C++ Runtime.
        if (!RedistributablePackage.IsInstalled(RedistributablePackageVersion.VC2015to2019x64))
        {
            urlSet.Add(new MissingDependency()
            {
                FriendlyName = "Visual C++ Redist x64",
                Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe",
                Parameters = dotNetCommandLineParams,
                Architecture = Architecture.Amd64
            });
        }

        if (!RedistributablePackage.IsInstalled(RedistributablePackageVersion.VC2015to2019x86))
        {
            urlSet.Add(new MissingDependency()
            {
                FriendlyName = "Visual C++ Redist x86",
                Url = "https://aka.ms/vs/17/release/vc_redist.x86.exe",
                Parameters = dotNetCommandLineParams,
                Architecture = Architecture.x86
            });
        }

        return urlSet;
    }

    // Keep the existing top-level exclusions and include all other runtime-bearing layouts.
    // Prune before recursion so an asset-heavy Mods/Apps tree is never enumerated.
    internal static IEnumerable<string> EnumerateRuntimeConfigs(string reloadedFolderPath)
    {
        var root = Path.GetFullPath(reloadedFolderPath);
        foreach (var file in Directory.EnumerateFiles(root, "*.runtimeconfig.json", SearchOption.TopDirectoryOnly))
            if (file.EndsWith(".runtimeconfig.json", StringComparison.Ordinal)) yield return file;

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (ExcludedRuntimeFolders.Contains(Path.GetFileName(directory))) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*.runtimeconfig.json", SearchOption.AllDirectories))
                if (file.EndsWith(".runtimeconfig.json", StringComparison.Ordinal)) yield return file;
        }
    }

    private static readonly HashSet<string> ExcludedRuntimeFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Apps", "Mods", "Plugins", "User", "Theme", "Assets"
    };

    /// <summary>
    /// [Requires Admin Permission]
    /// Finds all missing runtimes and silently installs them.
    /// </summary>
    /// <param name="folderPath">Path to the folder to check all .NET Runtime configurations.</param>
    /// <param name="downloadDirPath">Path to where the temporary runtimes should be downloaded to.</param>
    /// <param name="progress">Progress for the installation operation.</param>
    /// <param name="setCurrentStepDescription">Shows a description of the current runtime installation step.</param>
    /// <param name="token">Token allowing you to cancel the install task.</param>
    public static async Task CheckAndInstallMissingRuntimesAsync(string folderPath, string downloadDirPath, IProgress<double> progress, Action<string> setCurrentStepDescription = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // Get files with runtime configurations.
        setCurrentStepDescription?.Invoke("Searching for Missing Runtimes");
        var urlSet = await GetMissingDependencies(folderPath).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        await DownloadAndInstallRuntimesAsync(urlSet, downloadDirPath, progress, setCurrentStepDescription, token).ConfigureAwait(false);
    }


    /// <summary>
    /// [Requires Admin Permission]
    /// Finds all missing runtimes and silently installs them.
    /// </summary>
    /// <param name="urlSet">Set of all URLs and commandline arguments for the downloaded files. Obtained form running <see cref="GetMissingDependencies"/>.</param>
    /// <param name="downloadDirPath">Path to where the temporary runtimes should be downloaded to.</param>
    /// <param name="progress">Progress for the installation operation.</param>
    /// <param name="setCurrentStepDescription">Shows a description of the current runtime installation step.</param>
    /// <param name="token">Token allowing you to cancel the install task.</param>
    public static async Task DownloadAndInstallRuntimesAsync(IEnumerable<MissingDependency> urlSet, string downloadDirPath, IProgress<double> progress, Action<string> setCurrentStepDescription, CancellationToken token = default)
    {
        using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        await DownloadAndInstallRuntimesCoreAsync(urlSet, downloadDirPath, progress, setCurrentStepDescription, token,
            (dependency, path, report, cancellation) => DownloadRuntimeAsync(dependency, path, report, cancellation, client),
            (path, arguments, cancellation) => ExecuteAsAdminAsync(path, arguments, cancellation)).ConfigureAwait(false);
    }

    // Operations are injected only for controlled tests; production always uses the download/elevation adapters above.
    internal static async Task DownloadAndInstallRuntimesCoreAsync(IEnumerable<MissingDependency> dependencies,
        string downloadDirPath, IProgress<double> progress, Action<string> describe, CancellationToken token,
        Func<MissingDependency, string, IProgress<double>, CancellationToken, Task> download,
        Func<string, IEnumerable<string>, CancellationToken, Task<int>> install)
    {
        token.ThrowIfCancellationRequested();
        if (dependencies == null) throw new ArgumentNullException(nameof(dependencies));
        var items = dependencies.ToArray();
        if (items.Length == 0) { progress?.Report(1); return; }
        if (items.Any(item => item == null)) throw new ArgumentException("A runtime dependency is null.", nameof(dependencies));
        var directory = Path.Combine(Path.GetFullPath(downloadDirPath), "reloaded-runtimes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var ready = new BlockingCollection<KeyValuePair<MissingDependency, string>>(1);
        var gate = new object();
        double downloaded = 0;
        var installed = 0;
        void Report()
        {
            progress?.Report((0.8 * downloaded + 0.2 * installed) / items.Length);
        }
        try
        {
            describe?.Invoke("Downloading Runtimes...");
            var producer = Task.Run(async () =>
            {
                try
                {
                    for (var i = 0; i < items.Length; i++)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        var index = i;
                        var report = new InlineProgress(value =>
                        {
                            lock (gate)
                            {
                                downloaded = Math.Max(downloaded, index + Math.Max(0, Math.Min(1, value)));
                                Report();
                            }
                        });
                        var path = Path.Combine(directory, $"Framework.{index}.exe");
                        await download(items[index], path, report, cancellation.Token).ConfigureAwait(false);
                        cancellation.Token.ThrowIfCancellationRequested();
                        lock (gate) { downloaded = index + 1; Report(); }
                        ready.Add(new KeyValuePair<MissingDependency, string>(items[index], path), cancellation.Token);
                    }
                }
                catch { cancellation.Cancel(); throw; }
                finally { ready.CompleteAdding(); }
            });
            var consumer = Task.Run(async () =>
            {
                try
                {
                    foreach (var runtime in ready.GetConsumingEnumerable(cancellation.Token))
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        describe?.Invoke("Installing Runtime: " + runtime.Key.FriendlyName);
                        var exitCode = await install(runtime.Value, runtime.Key.Parameters ?? Array.Empty<string>(), cancellation.Token).ConfigureAwait(false);
                        if (exitCode != 0 && exitCode != 1641 && exitCode != 3010)
                            throw new InvalidOperationException($"Runtime installer '{runtime.Key.FriendlyName}' failed with exit code {exitCode}.");
                        cancellation.Token.ThrowIfCancellationRequested();
                        lock (gate) { installed++; Report(); }
                    }
                }
                catch { cancellation.Cancel(); throw; }
            });
            // WhenAll observes both failures and does not finish while either operation still owns a file/process.
            await Task.WhenAll(producer, consumer).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            progress?.Report(1);
        }
        finally
        {
            // This directory belongs only to this invocation. Preserve unrelated caller files.
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static async Task DownloadRuntimeAsync(MissingDependency dependency, string path, IProgress<double> progress,
        CancellationToken token, System.Net.Http.HttpClient client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(client.Timeout);
        try
        {
            var uri = new Uri(dependency.Url, UriKind.Absolute);
            if (uri.IsFile)
            {
                using var source = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                await CopyDownloadAsync(source, source.Length, path, progress, timeout.Token).ConfigureAwait(false);
                return;
            }
            using var response = await client.GetAsync(uri, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await CopyDownloadAsync(input, response.Content.Headers.ContentLength, path, progress, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"Runtime download timed out: {dependency.FriendlyName}", error);
        }
    }

    private static async Task CopyDownloadAsync(Stream input, long? length, string path, IProgress<double> progress, CancellationToken token)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long received = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
        {
            await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
            received += count;
            if (length > 0) progress?.Report(Math.Min(1, (double)received / length.Value));
        }
        if (length.HasValue && received != length.Value)
            throw new IOException("The runtime download ended before its declared content length was received.");
        progress?.Report(1);
    }

    internal static async Task<int> ExecuteAsAdminAsync(string filePath, IEnumerable<string> arguments, CancellationToken token,
        Func<ProcessStartInfo, Process> start = null)
    {
        token.ThrowIfCancellationRequested();
        filePath = Path.GetFullPath(filePath);
        var info = new ProcessStartInfo
        {
            FileName = filePath, UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(filePath)
        };
        info.SetArguments(arguments);
        using var process = (start ?? Process.Start)(info) ?? throw new InvalidOperationException("The runtime installer did not start.");
        // Do not abandon or forcibly interrupt an installer which may be changing system state.
        await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private sealed class InlineProgress : IProgress<double>
    {
        private readonly Action<double> _report;
        public InlineProgress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }

    private static void SetArguments(this ProcessStartInfo processStartInfo, IEnumerable<string> args)
    {
        processStartInfo.Arguments = String.Join(" ", args.Select(arg => 
        {
            if (arg.Contains('"')) 
                arg = arg.Replace("\"", "\"\"");

            if (arg.Contains(' ')) 
                arg = '"' + arg + '"';

            return arg;
        }));
    }
}

public class MissingDependency : IEquatable<MissingDependency>
{
    /// <summary>
    /// [Optional]
    /// Friendly name for the installation.
    /// </summary>
    public string FriendlyName { get; set; }

    /// <summary>
    /// URL for the runtime to be downloaded, or for the extracted runtime.
    /// </summary>
    public string Url { get; set; }

    /// <summary>
    /// Architecture of the runtime to be downloaded.
    /// </summary>
    public Architecture Architecture { get; set; }

    /// <summary>
    /// Commandline parameters to install the runtime components.
    /// </summary>
    public IEnumerable<string> Parameters { get; set; }

    /// <summary>
    /// Name of the .NET Framework, e.g. "Microsoft.WindowsDesktop.App".
    /// </summary>
    public FrameworkName? NetFrameworkName { get; set; }
    
    /// <summary>
    /// Optional version (if known).
    /// </summary>
    public string Version { get; set; }

    // Autogenerated by R#
    public bool Equals(MissingDependency other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return FriendlyName == other.FriendlyName && Url == other.Url && Architecture == other.Architecture && Equals(Parameters, other.Parameters) && NetFrameworkName == other.NetFrameworkName && Version == other.Version;
    }

    public override bool Equals(object obj)
    {
        if (obj is null) return false;
        if (ReferenceEquals(this, obj)) return true;
        if (obj.GetType() != GetType()) return false;
        return Equals((MissingDependency)obj);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = (FriendlyName != null ? FriendlyName.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (Url != null ? Url.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (int)Architecture;
            hashCode = (hashCode * 397) ^ (Parameters != null ? Parameters.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ NetFrameworkName.GetHashCode();
            hashCode = (hashCode * 397) ^ (Version != null ? Version.GetHashCode() : 0);
            return hashCode;
        }
    }
}
