using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The probe run itself: reads the model's largest context and identity, measures each candidate context, and decides
/// whether a stored result is still fresh.
/// </summary>
internal sealed partial class FitProbeService
{
    private const string JobLimitReason = "The measurement reached its 20 minute limit.";

    // What the server reports as the model's identity. A stored result is reused only while both parts still match.
    private sealed record ModelIdentity(string? Digest, string? Version);

    private async Task RunAsync(Job job)
    {
        JobState finalState = JobState.Complete;
        string? finalReason = null;
        bool measuring = false;
        using CancellationTokenSource jobLimit = new();
        jobLimit.CancelAfter(_jobCap);
        using CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, jobLimit.Token);
        HttpClient client = CreateMeasurementClient();
        try
        {
            ModelIdentity identity = await ReadIdentityAsync(client, job.Root, job.Model, work.Token);
            int[] contexts = await CandidateContextsAsync(client, job, work.Token);
            _measuringMachines.Begin(job.Root);
            measuring = true;
            await MeasureContextsAsync(job, new FitProbe(client), contexts, identity, work.Token);
        }
        catch (OperationCanceledException)
        {
            (finalState, finalReason) = CancelledOutcome(job, jobLimit);
        }
        catch (Exception exception)
        {
            // Any other error also ends the run as failed: a run that did not finish must never be recorded as complete.
            finalState = JobState.Failed;
            finalReason = exception.Message;
            _logger.LogWarning(exception, "A fit measurement for {Node} stopped unexpectedly.", job.Node);
        }
        finally
        {
            if (measuring) _measuringMachines.End(job.Root);
            (finalState, finalReason) = StopReasonFor(job, jobLimit, finalState, finalReason);
            DeleteJobMarker(job.Id);
            EndRun(job, finalState, finalReason);
        }
    }

    // Every request of a measurement goes through one client with no timeout: the job and size limits end it instead.
    private HttpClient CreateMeasurementClient()
    {
        HttpClient client = _clients.CreateClient(FleetHealthMonitor.HttpClientName);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    // The sizes to measure: the candidate sizes up to the model's largest context, or all of them when Ollama does not state one.
    private async Task<int[]> CandidateContextsAsync(HttpClient client, Job job, CancellationToken cancellationToken)
    {
        int? maximum = await ReadModelMaximumAsync(client, job.Root, job.Model, cancellationToken);
        return [.. CandidateContexts.Where(context => maximum is null || context <= maximum.Value)];
    }

    // A stop the user asked for wins over whatever state the run reached. Reaching the job limit before a complete run
    // marks it incomplete, so a run cut short is never recorded as complete.
    private static (JobState State, string? Reason) StopReasonFor(Job job, CancellationTokenSource jobLimit, JobState state, string? reason)
    {
        if (job.CancelReason is { } cancelReason)
        {
            return (JobState.Cancelled, cancelReason);
        }

        if (jobLimit.IsCancellationRequested && state == JobState.Complete)
        {
            return (JobState.Incomplete, JobLimitReason);
        }

        return (state, reason);
    }

    // Measures each candidate size in order, or reuses the stored result for a size whose model is unchanged.
    private async Task MeasureContextsAsync(Job job, FitProbe probe, int[] contexts, ModelIdentity identity, CancellationToken workToken)
    {
        FitProbeHistoryEntry[] history = [.. ReadHistory().Where(entry => entry.Node == job.Node && entry.Model == job.Model)];
        foreach (int context in contexts)
        {
            workToken.ThrowIfCancellationRequested();
            job.SetCurrent(context);
            FitProbeHistoryEntry? previous = history
                .Where(entry => entry.Context == context)
                .OrderByDescending(entry => entry.WhenUtc)
                .FirstOrDefault();
            if (!job.Force && IsFresh(previous, identity))
            {
                job.AddResult(ToResult(previous!) with { Reused = true });
                continue;
            }

            await MeasureContextAsync(job, probe, context, identity, workToken);
        }
    }

    // Measures one size under its own time limit, then records the result for the job and the stored history.
    private async Task MeasureContextAsync(Job job, FitProbe probe, int context, ModelIdentity identity, CancellationToken workToken)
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
            identity.Digest,
            identity.Version,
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
    private static (JobState State, string Reason) CancelledOutcome(Job job, CancellationTokenSource jobLimit)
    {
        if (job.CancelReason is { } reason)
        {
            return (JobState.Cancelled, reason);
        }

        if (jobLimit.IsCancellationRequested)
        {
            return (JobState.Incomplete, JobLimitReason);
        }

        return (JobState.Cancelled, "The measurement was stopped.");
    }

    // Once a measurement has ended, it leaves the active addresses and the listeners hear its final state. A failing listener is logged only.
    private void EndRun(Job job, JobState state, string? reason)
    {
        // In one step: who sees that the job has ended can start the next one on its machine.
        lock (_gate)
        {
            job.Finish(state, reason);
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

    private async Task<ModelIdentity> ReadIdentityAsync(HttpClient client, Uri root, string model, CancellationToken cancellationToken)
    {
        string? digest = null;
        string? version = null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MetadataTimeout);
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, OllamaAddress.TagsPath), timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                using JsonDocument tags = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                digest = DigestOf(tags.RootElement, model);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, OllamaAddress.VersionPath), timeout.Token);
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
        return new ModelIdentity(digest, version);
    }

    // The digest of the first listed model whose name means the same model, or null when Ollama lists none with one.
    private static string? DigestOf(JsonElement tags, string model)
    {
        if (!tags.TryGetProperty("models", out JsonElement models) || models.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string expected = NormalizeModel(model);
        foreach (JsonElement item in models.EnumerateArray())
        {
            string? name = item.TryGetProperty("name", out JsonElement nameValue) && nameValue.ValueKind == JsonValueKind.String
                ? nameValue.GetString()
                : null;
            if (name is not null && string.Equals(NormalizeModel(name), expected, StringComparison.OrdinalIgnoreCase) &&
                item.TryGetProperty("digest", out JsonElement digestValue) && digestValue.ValueKind == JsonValueKind.String)
            {
                return digestValue.GetString();
            }
        }

        return null;
    }

    private static bool IsFresh(FitProbeHistoryEntry? previous, ModelIdentity identity) =>
        previous is not null && identity.Digest is not null && identity.Version is not null &&
        string.Equals(previous.Digest, identity.Digest, StringComparison.Ordinal) &&
        string.Equals(previous.Version, identity.Version, StringComparison.Ordinal);

    /// <summary>Returns the speed and graphics-memory thresholds from the lab block of the fleet config.</summary>
    internal FitThresholds Thresholds()
    {
        FleetLabConfig settings = _config.Current.Lab ?? new FleetLabConfig();
        return new FitThresholds(settings.MinSpeedFraction, settings.FullFitShare, settings.ConstrainedSpeedFraction);
    }
}
