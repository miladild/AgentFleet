using System.Security.Cryptography;

namespace AgentFleet;

/// <summary>Downloads the pinned release files to this computer and refuses anything that is not exactly the pinned file.</summary>
internal sealed class EngineDownloader(IHttpClientFactory clients)
{
    /// <summary>The name of the HTTP client used for the downloads.</summary>
    public const string ClientName = "engine-install-download";

    private static readonly TimeSpan Limit = TimeSpan.FromHours(4);

    /// <summary>
    /// Downloads one file and returns its path. The size and the SHA-256 must be the pinned ones; otherwise the file is deleted and
    /// the download fails.
    /// </summary>
    public async Task<string> DownloadAsync(EngineFile file, string folder, Action<long> progress, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, file.Name);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            using HttpResponseMessage response = await clients.CreateClient(ClientName)
                .GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new EngineInstallException($"The download of {file.Name} failed: HTTP {(int)response.StatusCode}.");
            }

            string hash = await WriteAsync(response, file, path, progress, limit.Token);
            if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new EngineInstallException($"The SHA-256 of {file.Name} is not the pinned one, so the file was deleted and nothing was installed.");
            }

            return path;
        }
        catch (Exception exception)
        {
            File.Delete(path);
            throw exception switch
            {
                OperationCanceledException when !cancellationToken.IsCancellationRequested =>
                    new EngineInstallException($"The download of {file.Name} did not finish within {Limit.TotalHours:0} hours."),
                HttpRequestException => new EngineInstallException($"The download of {file.Name} failed: {exception.Message}"),
                _ => exception
            };
        }
    }

    private static async Task<string> WriteAsync(HttpResponseMessage response, EngineFile file, string path, Action<long> progress, CancellationToken cancellationToken)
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
            if (total > file.Bytes)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            progress(total);
        }

        return total == file.Bytes
            ? Convert.ToHexString(hash.GetHashAndReset())
            : throw new EngineInstallException($"The size of {file.Name} is not the pinned one, so the file was deleted and nothing was installed.");
    }
}
