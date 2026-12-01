namespace AgentFleet;

/// <summary>How the project stood after a round, by what the approved check said.</summary>
/// <param name="Compiles">False when the check printed compile, syntax or build errors.</param>
/// <param name="Failures">How many failing names (or, when it does not build, distinct error codes) the check printed.</param>
internal readonly record struct RoundScore(bool Compiles, int Failures)
{
    /// <summary>
    /// Worse than the best round so far: code that stopped building where it used to build, or more failing names. Fewer
    /// failures that come with code that no longer builds do not count as better: no test ran.
    /// </summary>
    public bool IsWorseThan(RoundScore best) =>
        (best.Compiles && !Compiles) || (Compiles == best.Compiles && Failures > best.Failures);

    /// <summary>
    /// The score of a failed check, or null when its output names no failures (a hash of it cannot be counted). Code that does not
    /// build scores as one defect when the output names nothing, so a file that does not load is never scored as better than one that runs.
    /// </summary>
    public static RoundScore? Of(FailureFingerprint signature, string? checkOutput)
    {
        if (signature.Items.Count > 0)
        {
            return new RoundScore(!PlanFailure.BuildBroken(checkOutput) && !signature.Items.Any(PlanFailure.IsBuildErrorCode), signature.Items.Count);
        }

        return PlanFailure.BuildBroken(checkOutput) ? new RoundScore(false, 1) : null;
    }

    public string Describe() => Compiles
        ? $"{Failures} failing"
        : $"code that does not build ({Failures} error code{(Failures == 1 ? string.Empty : "s")})";
}
