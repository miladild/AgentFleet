namespace AgentFleet;

/// <summary>
/// What a person needs to know about a step whose check kept failing: how much was tried, what still fails, which help was not
/// allowed and what to look at first. It says only what the run log shows.
/// </summary>
internal static class ParkAdvice
{
    private const int NamesShown = 4;

    /// <summary>The sentences for the parking message, each with a leading space; empty when no round had a failed check.</summary>
    internal static string For(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, PlanRunnerServices services)
    {
        int rounds = passes.Sum(pass => pass.FailedRounds);
        if (rounds == 0)
        {
            return string.Empty;
        }

        string total = passes.Count > 1 ? $" In all it had {rounds} failed rounds in {passes.Count} passes." : string.Empty;
        return total + StillFailing(passes) + IdleRounds(passes[^1]) + ClosedHub(plan, step, passes, services);
    }

    private static string StillFailing(IReadOnlyList<StepPass> passes)
    {
        // The tests that failed at the end of every pass, in the order of the last one.
        string[] names = [.. passes.Reverse().Select(pass => RepairMessages.FailingNames(pass.EndSignature))
            .Aggregate((left, right) => [.. left.Intersect(right)])];
        if (names.Length == 0)
        {
            return string.Empty;
        }

        string shown = string.Join("; ", names.Take(NamesShown)) + (names.Length > NamesShown ? $"; and {names.Length - NamesShown} more" : string.Empty);
        return passes.Count == 1
            ? $" Still failing: {shown}."
            : $" Failing at the end of every pass: {shown}. When the same tests fail in every pass, the tests themselves may contradict the project: " +
              "check them before you retry.";
    }

    private static string IdleRounds(StepPass last) => last.IdleRoundsAtEnd switch
    {
        0 => string.Empty,
        1 => " The last round changed nothing in the project.",
        int count => $" The last {count} rounds changed nothing in the project."
    };

    private static string ClosedHub(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, PlanRunnerServices services)
    {
        if (services.HubName is not { } hub || passes.Any(pass => pass.Used(hub)))
        {
            return string.Empty;
        }

        if (services.HubModeDeclineReason(plan, step) is not null)
        {
            return " The hub was not allowed to help, because Hub mode is Conservative. To let it help, switch Hub mode to Aggressive and retry this step.";
        }

        return PlanRecoveryScope.AllowsHubRescue(plan, step)
            ? string.Empty
            : " The hub was not allowed to help, because recovery for this step is worker only.";
    }
}
