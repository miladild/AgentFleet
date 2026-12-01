namespace AgentFleet;

/// <summary>A model download in progress (or just finished) on one machine.</summary>
internal sealed record ModelPullStatus(
    string Id,
    string Url,
    string Model,
    string State,
    string Status,
    long Completed,
    long Total,
    string? Error,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc);
