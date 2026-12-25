namespace AgentFleet;

/// <summary>How the project stood after a round, by what the approved check said.</summary>
/// <param name="Compiles">False when the check printed compile, syntax or build errors.</param>
/// <param name="Failures">How many failing names (or, when it does not build, distinct error codes) the check printed.</param>
/// <param name="Broken">How many of the failing tests passed before the step's changes, where that is known.</param>
internal readonly record struct RoundScore(bool Compiles, int Failures, int Broken = 0)
{
    /// <summary>
    /// Worse than the best round so far: code that does not build when the best round did, more tests broken that passed before,
    /// or more failing names. New tests that pass do not make up for old ones that broke. Fewer failures that come with code that does not build do not count as better: no test ran.
    /// </summary>
    public bool IsWorseThan(RoundScore best) =>
        (best.Compiles && !Compiles) || (Compiles == best.Compiles && (Broken, Failures).CompareTo((best.Broken, best.Failures)) > 0);

    /// <summary>
    /// The score of a failed check, or null when its output names no failures (a hash of it cannot be counted). Code that does not
    /// build scores as one defect when the output names nothing, so a file that does not load is never scored as better than one that runs.
    /// </summary>
    public static RoundScore? Of(FailureFingerprint signature, string? checkOutput, int broken = 0)
    {
        if (signature.Items.Count > 0)
        {
            return new RoundScore(!PlanFailure.BuildBroken(checkOutput) && !signature.Items.Any(PlanFailure.IsBuildErrorCode), signature.Items.Count, broken);
        }

        return PlanFailure.BuildBroken(checkOutput) ? new RoundScore(false, 1) : null;
    }

    /// <summary>The part of the wording that says how many of the failing tests passed before; empty when none did.</summary>
    public string BrokenPart() => Broken == 0 ? string.Empty : $", {Broken} of them passed before";

    /// <summary>The score as the run log words it: the failing count, or that the code does not build.</summary>
    public string Describe() => this is { Compiles: true, Failures: 0 } ? "a passing check" : Compiles
        ? $"{Failures} failing{BrokenPart()}"
        : $"code that does not build ({Failures} error code{(Failures == 1 ? string.Empty : "s")})";
}
