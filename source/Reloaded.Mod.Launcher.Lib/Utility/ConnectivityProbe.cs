using System.Net.Http;

namespace Reloaded.Mod.Launcher.Lib.Utility;

internal static class ConnectivityProbe
{
    internal static async Task<bool> CheckAsync(HttpClient client, IEnumerable<string> urls, TimeSpan budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (budget <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(budget));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(budget);
        var pending = urls.Select(url => ProbeAsync(client, url, timeout.Token)).ToList();
        try
        {
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(timeout.Token).ConfigureAwait(false);
                pending.Remove(completed);
                var reachable = await completed.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (reachable) return true;
            }
            token.ThrowIfCancellationRequested();
            return false;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        finally { timeout.Cancel(); }
    }

    private static async Task<bool> ProbeAsync(HttpClient client, string url, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        // Connectivity is advisory. Observe failures even if a losing request finishes after the deadline.
        catch (Exception) { return false; }
    }
}
