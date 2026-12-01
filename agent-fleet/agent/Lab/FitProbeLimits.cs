namespace AgentFleet;

/// <summary>The time limits of a fit measurement: one size, and the whole job. A null limit keeps its default.</summary>
internal sealed record FitProbeLimits(TimeSpan? SizeCap = null, TimeSpan? JobCap = null);
