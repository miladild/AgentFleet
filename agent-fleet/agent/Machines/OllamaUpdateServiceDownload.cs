using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AgentFleet;

// Downloading the release file and checking its size and hash, and the addresses that get updated.
internal sealed partial class OllamaUpdateService
{
    private async Task<string> DownloadAsync(Uri url, string path, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timings.DownloadLimit);
        try
        {
            HttpClient client = _clients.CreateClient(DownloadClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("agent-fleet", "1"));
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            EnsureDownloadable(response);
            return await WriteWithHashAsync(response, path, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OllamaUpdateException($"The download did not finish within {_timings.DownloadLimit.TotalMinutes:0} minutes. Nothing on this machine was changed.");
        }
        catch (HttpRequestException exception)
        {
            throw new OllamaUpdateException($"The download failed: {exception.Message}. Nothing on this machine was changed.");
        }
    }

    private static void EnsureDownloadable(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new OllamaUpdateException($"The download failed: HTTP {(int)response.StatusCode}. Nothing on this machine was changed.");
        }

        if (response.Content.Headers.ContentLength > MaxDownloadBytes)
        {
            throw new OllamaUpdateException("The download is larger than an Ollama installer should be, so it was refused.");
        }
    }

    private async Task<string> WriteWithHashAsync(HttpResponseMessage response, string path, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using FileStream target = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxDownloadBytes)
            {
                throw new OllamaUpdateException("The download is larger than an Ollama installer should be, so it was stopped.");
            }

            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    internal static async Task<string> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new InvalidDataException("The answer was larger than expected and was not read.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private void DeleteQuietly(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The temporary update folder could not be removed: {Reason}", exception.Message);
        }
    }

    private static string FirstLine(string text)
    {
        string line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        return line.Length <= 200 ? line : line[..200] + "...";
    }

    private OllamaRelease? Latest(out DateTimeOffset checkedAt)
    {
        lock (_gate)
        {
            checkedAt = _checkedAtUtc;
            return _release;
        }
    }

    private void Prune()
    {
        DateTimeOffset cutoff = _clock.GetUtcNow() - KeepFinished;
        foreach ((string id, Job job) in _jobs)
        {
            if (job.State is Done or Failed && job.FinishedAtUtc < cutoff)
            {
                _jobs.TryRemove(id, out _);
            }
        }
    }

    // ---- Describing machines ----------------------------------------------------------------------------------

    private sealed record Endpoint(Uri Root, IReadOnlyList<FleetNodeConfig> Nodes)
    {
        /// <summary>The first machine at this address that has an update method.</summary>
        public FleetNodeConfig? Updatable => Nodes.FirstOrDefault(node => node.OllamaUpdate?.CanUpdate == true);
    }

    /// <summary>The configured machines grouped by their Ollama address. A vision machine that is turned off is never contacted, so it is left out.</summary>
    private IReadOnlyList<Endpoint> Endpoints()
    {
        var groups = new Dictionary<string, List<FleetNodeConfig>>(StringComparer.Ordinal);
        var roots = new Dictionary<string, Uri>(StringComparer.Ordinal);
        foreach (FleetNodeConfig node in _config().Nodes)
        {
            if (node.Vision && NodeVisionMode.Normalize(node.VisionMode) == NodeVisionMode.Off)
            {
                continue;
            }

            if (!OllamaAddress.TryGetRoot(node.Url, out Uri root))
            {
                continue;
            }

            if (!groups.TryGetValue(root.AbsoluteUri, out List<FleetNodeConfig>? list))
            {
                groups[root.AbsoluteUri] = list = [];
                roots[root.AbsoluteUri] = root;
            }

            list.Add(node);
        }

        return groups.Select(pair => new Endpoint(roots[pair.Key], pair.Value)).ToList();
    }
}
