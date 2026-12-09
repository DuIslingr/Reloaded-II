using System.Net.Http;
using FileMode = System.IO.FileMode;

namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>A raw pack download for the existing cancellable download dialog; it never installs a mod.</summary>
internal sealed class PackDownloadPackage : ObservableObject, IDownloadablePackage
{
    private readonly Uri _url;
    private readonly string _path;
    private readonly HttpClient _client;
    private readonly TimeSpan _budget;
    public PackDownloadPackage(Uri url, string path, HttpClient client, TimeSpan budget)
    { _url = url; _path = path; _client = client; _budget = budget; }
    public string Name => string.IsNullOrEmpty(Path.GetFileName(_url.LocalPath)) ? "Mod pack" : Path.GetFileName(_url.LocalPath);
    public string Source => _url.Host;
    public string? Id => null;
    public string? Authors => null;
    public Submitter? Submitter => null;
    public string? Description => null;
    public NuGetVersion? Version => null;
    public long? FileSize { get; private set; }
    public string? MarkdownReadme => null;
    public DownloadableImage[]? Images => null;
    public Uri? ProjectUri => null;
    public long? LikeCount => null;
    public long? ViewCount => null;
    public long? DownloadCount => null;
    public DateTime? Published => null;
    public string? Changelog => null;
    public string[]? Tags { get; set; }

    public async Task<string> DownloadAsync(string packageFolder, IProgress<double>? progress, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(_budget);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _url);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            FileSize = response.Content.Headers.ContentLength;
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                received += read;
                if (FileSize > 0) progress?.Report(Math.Min(1, (double)received / FileSize.Value));
            }
            timeout.Token.ThrowIfCancellationRequested();
            if (FileSize.HasValue && received != FileSize.Value) throw new IOException("The pack download ended before its declared length was received.");
            progress?.Report(1);
            return _path;
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        { throw new TimeoutException("The pack download exceeded its time limit.", error); }
    }
}
