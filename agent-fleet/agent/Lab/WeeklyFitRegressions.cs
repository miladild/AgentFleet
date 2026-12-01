using System.Globalization;

namespace AgentFleet;

/// <summary>
/// How a weekly measurement compares with the previous measurement of the same machine and model. A regression is one of:
/// the recommended context went down by at least one size either run probed, the model no longer fully fits on the
/// graphics card, or the speed at one size fell by more than a quarter.
/// </summary>
internal static class WeeklyFitRegressions
{
    /// <summary>A speed that falls by more than this share, at the same context size, is a regression.</summary>
    public const double MaximumSpeedDrop = 0.25;

    /// <summary>A run can be compared only when it measured at least one speed.</summary>
    public static bool CanCompare(IReadOnlyList<FitPoint> points) => points.Any(IsMeasuredSpeed);

    /// <summary>The ways the current run is worse than the previous one. Empty when it is not worse.</summary>
    public static IReadOnlyList<string> Find(IReadOnlyList<FitPoint> previous, IReadOnlyList<FitPoint> current, FitThresholds thresholds)
    {
        FitRecommendation before = FitProbe.Recommend(previous, thresholds);
        FitRecommendation now = FitProbe.Recommend(current, thresholds);
        var reasons = new List<string>();

        if (before.Context is int earlier)
        {
            int[] sizes = previous.Concat(current).Select(point => point.Context).Distinct().Order().ToArray();
            int earlierPlace = Array.IndexOf(sizes, earlier);
            int laterPlace = now.Context is int later ? Array.IndexOf(sizes, later) : -1;
            if (laterPlace < earlierPlace)
            {
                reasons.Add(now.Context is int lowered
                    ? $"the recommended context went from {earlier} to {lowered}"
                    : $"no context size is recommended any more (it was {earlier})");
            }
        }

        if (before.Context is not null && !before.DoesNotFullyFit && now.DoesNotFullyFit)
        {
            reasons.Add("the model no longer fully fits on the graphics card");
        }

        string? drop = SpeedDrop(previous, current);
        if (drop is not null)
        {
            reasons.Add(drop);
        }

        return reasons;
    }

    // Reports the largest fall, when one size lost more than MaximumSpeedDrop of its speed.
    private static string? SpeedDrop(IReadOnlyList<FitPoint> previous, IReadOnlyList<FitPoint> current)
    {
        FitPoint? worstEarlier = null;
        FitPoint? worstLater = null;
        foreach (FitPoint earlier in previous.Where(IsMeasuredSpeed))
        {
            FitPoint? later = current.FirstOrDefault(point => point.Context == earlier.Context && IsMeasuredSpeed(point));
            if (later is null || later.TokensPerSecond!.Value >= earlier.TokensPerSecond!.Value * (1 - MaximumSpeedDrop))
            {
                continue;
            }

            if (worstLater is null ||
                later.TokensPerSecond!.Value / earlier.TokensPerSecond!.Value <
                worstLater.TokensPerSecond!.Value / worstEarlier!.TokensPerSecond!.Value)
            {
                worstEarlier = earlier;
                worstLater = later;
            }
        }

        if (worstEarlier is null || worstLater is null)
        {
            return null;
        }

        double was = worstEarlier.TokensPerSecond!.Value;
        double nowSpeed = worstLater.TokensPerSecond!.Value;
        string percent = Math.Round((1 - nowSpeed / was) * 100).ToString("0", CultureInfo.InvariantCulture);
        return $"speed at {worstLater.Context} went from {was.ToString("0.0", CultureInfo.InvariantCulture)} to " +
               $"{nowSpeed.ToString("0.0", CultureInfo.InvariantCulture)} tokens per second (down {percent} percent)";
    }

    private static bool IsMeasuredSpeed(FitPoint point) => point.Status == FitStatus.Ok && point.TokensPerSecond is not null;
}
