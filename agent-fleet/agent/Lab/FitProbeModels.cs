namespace AgentFleet;

internal sealed record FitProbeSizeResult(
    int Context,
    string Status,
    double? GpuShare,
    double? TokensPerSecond,
    double? LoadSeconds,
    string? Detail,
    DateTimeOffset CompletedAtUtc,
    bool Reused = false);

internal sealed record FitProbeJobSnapshot(
    string Id,
    string Node,
    string Model,
    string State,
    int? CurrentContext,
    IReadOnlyList<FitProbeSizeResult> Results,
    FitRecommendation Recommendation,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    string? Reason);

/// <summary>NeedsConfirmation is set only for a refusal of a machine on this computer, so the browser can ask before it measures.</summary>
internal sealed record FitProbeStartResult(FitProbeJobSnapshot? Job, string? Reason, bool NeedsConfirmation = false);

/// <summary>
/// <see cref="FullFitShare"/> is the share of the model that had to sit in graphics memory for a size to count as fully
/// on the card when the recommendation was worked out, so the browser words each size the same way the backend judged it.
/// </summary>
internal sealed record FitProbeLatestResult(
    string Node,
    string Model,
    IReadOnlyList<FitProbeSizeResult> Results,
    FitRecommendation Recommendation,
    DateTimeOffset MeasuredAtUtc,
    bool Stale,
    string? StaleReason,
    double FullFitShare = 0.90);

internal sealed record FitProbeHistoryEntry(
    string JobId,
    DateTimeOffset WhenUtc,
    string Address,
    string Node,
    string Model,
    string? Digest,
    string? Version,
    int Context,
    string Status,
    double? GpuShare,
    double? TokensPerSecond,
    double? LoadSeconds,
    string? Detail);
