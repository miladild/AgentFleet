namespace AgentFleet;

/// <summary>
/// Chooses the context size to recommend from the measured points, and writes the reason shown to the user.
/// </summary>
internal sealed partial class FitProbe
{
    /// <summary>Recommends the largest context size that keeps enough speed, judged against the smallest size measured.</summary>
    public static FitRecommendation Recommend(IReadOnlyList<FitPoint> points, FitThresholds? thresholds = null)
    {
        thresholds ??= new FitThresholds();
        List<FitPoint> ok = points.Where(point => point.Status == FitStatus.Ok).OrderBy(point => point.Context).ToList();
        if (ok.Count == 0)
        {
            return new FitRecommendation(null, false, "No size could be measured.");
        }

        if (ok.All(point => point.GpuShare == 0))
        {
            return new FitRecommendation(
                null,
                false,
                "This machine runs the model on its processor; there is no graphics-card fit to recommend.");
        }

        FitPoint? baseline = ok.FirstOrDefault(point => point.TokensPerSecond is not null);
        if (baseline is null)
        {
            return new FitRecommendation(null, false, "No speed could be measured.");
        }

        bool doesNotFullyFit = baseline.GpuShare is double share && share < thresholds.FullFitShare;
        double fraction = doesNotFullyFit
            ? Math.Max(thresholds.ConstrainedSpeedFraction, thresholds.MinSpeedFraction)
            : thresholds.MinSpeedFraction;
        double floor = baseline.TokensPerSecond!.Value * fraction;
        // A model that fits at the smallest size is only offered sizes that still fit on the card; one that already
        // spills is judged on speed alone, against the stricter floor.
        // The baseline always keeps its own speed, so it is the fallback when no other size is listed as a candidate.
        FitPoint largest = LargestAtFloor(ok, floor, doesNotFullyFit, thresholds) ?? baseline;

        return new FitRecommendation(
            largest.Context,
            doesNotFullyFit,
            DescribeRecommendation(baseline, largest, fraction, doesNotFullyFit));
    }

    // Says in plain words which size was chosen, the speed it keeps, and whether the model fits on the card.
    private static string DescribeRecommendation(FitPoint baseline, FitPoint largest, double fraction, bool doesNotFullyFit)
    {
        string percent = Math.Round(fraction * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        string reason =
            $"{largest.Context} keeps at least {percent}% of the speed at the smallest size measured ({baseline.Context})";
        reason += doesNotFullyFit ? "." : " and stays on the graphics card.";
        if (doesNotFullyFit)
        {
            reason += " The model does not fully fit on the graphics card even at the smallest size, so a stricter speed floor was used.";
        }

        reason += " Speed only, not coding skill.";
        return reason;
    }

    private static FitPoint? LargestAtFloor(IReadOnlyList<FitPoint> ok, double floor, bool doesNotFullyFit, FitThresholds thresholds) =>
        ok.Where(point => point.TokensPerSecond is double speed && speed >= floor &&
                          (doesNotFullyFit || point.GpuShare is null || point.GpuShare >= thresholds.FullFitShare))
            .MaxBy(point => point.Context);
}
