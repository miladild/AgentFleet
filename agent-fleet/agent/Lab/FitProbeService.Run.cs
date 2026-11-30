using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

// The probe run itself: reading the model's largest context and identity, sizing each candidate context, and deciding whether a stored result is still fresh.
internal sealed partial class FitProbeService
{
    private async Task RunAsync(Job job)
    {
        string finalState = "complete";
        string? finalReason = null;
        bool measuring = false;
        using CancellationTokenSource jobLimit = new();
        jobLimit.CancelAfter(_jobCap);
        using CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, jobLimit.Token);
        HttpClient client = _clients.CreateClient(FleetHealthMonitor.HttpClientName);
        client.Timeout = Timeout.InfiniteTimeSpan;
        try
        {
            (string? digest, string? version) = await ReadIdentityAsync(client, job.Root, job.Model, work.Token);
            int? maximum = await ReadModelMaximumAsync(client, job.Root, job.Model, work.Token);
            int[] contexts = CandidateContexts.Where(context => maximum is null || context <= maximum.Value).ToArray();
            _measuringMachines.Begin(job.Root);
            measuring = true;
            FitProbe probe = new(client);
            FitProbeHistoryEntry[] history = ReadHistory()
                .Where(entry => entry.Node == job.Node && entry.Model == job.Model)
                .ToArray();

            foreach (int context in contexts)
            {
                work.Token.ThrowIfCancellationRequested();
                job.SetCurrent(context);
                FitProbeHistoryEntry? previous = history
                    .Where(entry => entry.Context == context)
                    .OrderByDescending(entry => entry.WhenUtc)
                    .FirstOrDefault();
                if (!job.Force && IsFresh(previous, digest, version))
                {
                    job.AddResult(ToResult(previous!) with { Reused = true });
                    continue;
                }

                using CancellationTokenSource sizeLimit = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
                sizeLimit.CancelAfter(_sizeCap);
                FitPoint point;
                try
                {
                    point = await probe.MeasureAsync(job.Root, job.Model, context, sizeLimit.Token);
                }
                catch (OperationCanceledException) when (sizeLimit.IsCancellationRequested && !work.IsCancellationRequested)
                {
                    point = new FitPoint(context, FitStatus.Error, null, null, null, "timed out");
                }

                FitProbeHistoryEntry entry = new(
                    job.Id,
                    DateTimeOffset.UtcNow,
                    HostPort(job.Root),
                    job.Node,
                    job.Model,
                    digest,
                    version,
                    context,
                    StatusName(point.Status),
                    point.GpuShare,
                    point.TokensPerSecond,
                    point.LoadSeconds,
                    point.Detail);
                job.AddResult(ToResult(entry));
                AppendHistory(entry);
            }
        }
        catch (OperationCanceledException)
        {
            if (job.CancelReason is { } reason)
            {
                finalState = "cancelled";
                finalReason = reason;
            }
            else if (jobLimit.IsCancellationRequested)
            {
                finalState = "incomplete";
                finalReason = "The measurement reached its 20 minute limit.";
            }
            else
            {
                finalState = "cancelled";
                finalReason = "The measurement was stopped.";
            }
        }
        catch (Exception exception)
        {
            // Any other error also ends the run as failed: a run that did not finish must never be recorded as complete.
            finalState = "failed";
            finalReason = exception.Message;
            _logger.LogWarning(exception, "A fit measurement for {Node} stopped unexpectedly.", job.Node);
        }
        finally
        {
            if (measuring)
            {
                _measuringMachines.End(job.Root);
            }

            if (job.CancelReason is { } reason)
            {
                finalState = "cancelled";
                finalReason = reason;
            }
            else if (jobLimit.IsCancellationRequested && finalState == "complete")
            {
                finalState = "incomplete";
                finalReason = "The measurement reached its 20 minute limit.";
            }

            job.Finish(finalState, finalReason);
            DeleteJobMarker(job.Id);
            lock (_gate)
            {
                _activeAddresses.Remove(job.Address);
            }

            FitProbeJobSnapshot snapshot = job.Snapshot();
            try
            {
                Finished?.Invoke(snapshot);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "A fit measurement completion listener failed.");
            }
        }
    }

    private async Task<int?> ReadModelMaximumAsync(HttpClient client, Uri root, string model, CancellationToken cancellationToken)
    {
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(MetadataTimeout);
            using HttpResponseMessage response = await client.PostAsJsonAsync(OllamaAddress.Endpoint(root, "api/show"), new { model }, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            using JsonDocument show = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return ContextSizeChatClient.MaxContext(show.RootElement);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<(string? Digest, string? Version)> ReadIdentityAsync(HttpClient client, Uri root, string model, CancellationToken cancellationToken)
    {
        string? digest = null;
        string? version = null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MetadataTimeout);
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, "api/tags"), timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                using JsonDocument tags = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (tags.RootElement.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Array)
                {
                    string expected = NormalizeModel(model);
                    foreach (JsonElement item in models.EnumerateArray())
                    {
                        string? name = item.TryGetProperty("name", out JsonElement nameValue) && nameValue.ValueKind == JsonValueKind.String
                            ? nameValue.GetString()
                            : null;
                        if (name is not null && string.Equals(NormalizeModel(name), expected, StringComparison.OrdinalIgnoreCase) &&
                            item.TryGetProperty("digest", out JsonElement digestValue) && digestValue.ValueKind == JsonValueKind.String)
                        {
                            digest = digestValue.GetString();
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, "api/version"), timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (document.RootElement.TryGetProperty("version", out JsonElement value) && value.ValueKind == JsonValueKind.String)
                    version = value.GetString();
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
        return (digest, version);
    }

    private bool IsFresh(FitProbeHistoryEntry? previous, string? digest, string? version) =>
        previous is not null && digest is not null && version is not null &&
        string.Equals(previous.Digest, digest, StringComparison.Ordinal) &&
        string.Equals(previous.Version, version, StringComparison.Ordinal);

    internal FitThresholds Thresholds()
    {
        FleetLabConfig settings = _config.Current.Lab ?? new FleetLabConfig();
        return new FitThresholds(settings.MinSpeedFraction, settings.FullFitShare, settings.ConstrainedSpeedFraction);
    }
}
