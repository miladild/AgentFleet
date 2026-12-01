namespace AgentFleet;

/// <summary>What one measured context size turned out to be.</summary>
internal enum FitStatus
{
    Ok,
    DoesNotFit,
    Error
}

/// <summary>
/// One context size measured for one model on one machine. Speed and load time come from the model's own reply;
/// <see cref="GpuShare"/> is the part of the model that sits in graphics memory (1 means all of it, 0 means none).
/// </summary>
internal sealed record FitPoint(
    int Context,
    FitStatus Status,
    double? GpuShare,
    double? TokensPerSecond,
    double? LoadSeconds,
    string? Detail);

/// <summary>
/// How much speed and graphics-memory fit a recommendation asks for. A model that already spills to the processor
/// at the smallest size is held to the stricter <see cref="ConstrainedSpeedFraction"/>, because each larger size
/// spills more and the speed drops further.
/// </summary>
internal sealed record FitThresholds(double MinSpeedFraction = 0.70, double FullFitShare = 0.90, double ConstrainedSpeedFraction = 0.80);

/// <summary>The context size to use for the one model that was measured. It never names a model.</summary>
internal sealed record FitRecommendation(int? Context, bool DoesNotFullyFit, string Reason);
