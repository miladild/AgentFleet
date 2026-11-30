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
            await MeasureContextsAsync(job, probe, history, contexts, digest, version, work.Token);
        }
        catch (OperationCanceledException)
        {
            (finalState, finalReason) = CancelledOutcome(job, jobLimit);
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
            ReleaseRun(job);
        }
    }

    // Measures each candidate size in order, or reuses the stored result for a size whose model is unchanged.
    private async Task MeasureContextsAsync(Job job, FitProbe probe, FitProbeHistoryEntry[] history, int[] contexts,
        string? digest, string? version, CancellationToken workToken)
    {
        foreach (int context in contexts)
        {
            workToken.ThrowIfCancellationRequested();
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

            await MeasureContextAsync(job, probe, context, digest, version, workToken);
        }
    }

    // Measures one size under its own time limit, then records the result for the job and the stored history.
    private async Task MeasureContextAsync(Job job, FitProbe probe, int context, string? digest, string? version, CancellationToken workToken)
    {
        using CancellationTokenSource sizeLimit = CancellationTokenSource.CreateLinkedTokenSource(workToken);
        sizeLimit.CancelAfter(_sizeCap);
        FitPoint point;
        try
        {
            point = await probe.MeasureAsync(job.Root, job.Model, context, sizeLimit.Token);
        }
        catch (OperationCanceledException) when (sizeLimit.IsCancellationRequested && !workToken.IsCancellationRequested)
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

    // The final state of a measurement that was cancelled: stopped with a reason, or stopped by the 20 minute limit.
    private static (string State, string Reason) CancelledOutcome(Job job, CancellationTokenSource jobLimit)
    {
        if (job.CancelReason is { } reason)
        {
            return ("cancelled", reason);
        }

        if (jobLimit.IsCancellationRequested)
        {
            return ("incomplete", "The measurement reached its 20 minute limit.");
        }

        return ("cancelled", "The measurement was stopped.");
    }

    // Once a measurement has ended, it leaves the active addresses and the listeners hear its final state. A failing listener is logged only.
    private void ReleaseRun(Job job)
    {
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
