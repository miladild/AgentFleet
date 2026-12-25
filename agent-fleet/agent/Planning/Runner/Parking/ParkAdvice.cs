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
        // A last try the hub could not take has no round, so it says nothing about what still fails.
        StepPass[] worked = [.. passes.Where(pass => !pass.IsHubLastTry || pass.FailedRounds > 0)];
        int rounds = worked.Sum(pass => pass.FailedRounds);
        if (rounds == 0)
        {
            return string.Empty;
        }

        string total = worked.Length > 1 ? $" In all it had {rounds} failed rounds in {worked.Length} passes." : string.Empty;
        return total + StillFailing(worked) + IdleRounds(worked[^1]) + HubHelp(plan, step, passes, services);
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

    // What the hub did for the step, or why it did nothing. Empty when it worked on the step as the hub mode allows.
    private static string HubHelp(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, PlanRunnerServices services)
    {
        if (passes[^1].IsHubLastTry)
        {
            return passes[^1].FailedRounds > 0
                ? " The hub has had its one last try too. Retrying the step gives the workers and then the hub fresh tries."
                : string.Empty;
        }

        if (services.HubName is not { } hub || passes.Any(pass => pass.Used(hub)))
        {
            return string.Empty;
        }

        if (services.AllowsHubLastTry(plan, step))
        {
            return " The hub did not take its one last try, because the plan's run deadline has passed.";
        }

        if (services.HubModeDeclineReason(plan, step) is not null)
        {
            return " The hub was not allowed to help with this step, because Hub mode is Conservative. To let it help, switch Hub mode to Aggressive and retry this step.";
        }

        return PlanRecoveryScope.AllowsHubRescue(plan, step)
            ? string.Empty
            : " The hub was not allowed to help, because recovery for this step is worker only.";
    }
}
