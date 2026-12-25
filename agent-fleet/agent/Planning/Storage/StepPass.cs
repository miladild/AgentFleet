namespace AgentFleet;

/// <summary>
/// One pass of a step over the repair ladder, read from the run log. The first pass starts when the step last got a fresh start
/// from the user; every automatic retry starts another one, and so does the hub's one last try.
/// </summary>
internal sealed class StepPass
{
    private readonly int _stepId;
    // The events of the pass, those of other steps included.
    private readonly List<PlanRunEvent> _events = [];

    private StepPass(int stepId, bool hubLastTry = false)
    {
        _stepId = stepId;
        IsHubLastTry = hubLastTry;
    }

    /// <summary>The passes of a step since the user last gave it a fresh start, oldest first. There is always at least one.</summary>
    internal static IReadOnlyList<StepPass> Of(PlanRecord plan, int stepId)
    {
        List<StepPass> passes = [new(stepId)];
        foreach (PlanRunEvent runEvent in plan.Events ?? [])
        {
            bool retried = runEvent.Kind == RunEventKind.StepRetried && runEvent.StepId == stepId;
            bool approved = runEvent.Kind == RunEventKind.RetryApproved && (runEvent.StepId is null || runEvent.StepId == stepId);
            bool byTheRunner = runEvent.FailureClass is FleetPlanStore.AutoRetryClass or FleetPlanStore.HubLastTryClass;
            if (approved || (retried && !byTheRunner))
            {
                passes = [new(stepId)];
            }
            else if (retried)
            {
                passes.Add(new StepPass(stepId, hubLastTry: runEvent.FailureClass == FleetPlanStore.HubLastTryClass));
            }
            else
            {
                passes[^1]._events.Add(runEvent);
            }
        }

        return passes;
    }

    /// <summary>Whether the step is in the hub's one last try now: it started, and the user has not given the step a fresh start since.</summary>
    internal static bool InHubLastTry(PlanRecord plan, int stepId) => Of(plan, stepId)[^1].IsHubLastTry;

    /// <summary>Whether this pass is the hub's one last try. It is always the last pass.</summary>
    internal bool IsHubLastTry { get; }

    /// <summary>The step's own events in this pass.</summary>
    internal IEnumerable<PlanRunEvent> StepEvents => _events.Where(runEvent => runEvent.StepId == _stepId);

    /// <summary>The rounds of the pass whose check ran and failed.</summary>
    internal int FailedRounds => StepEvents.Count(RepairRungs.IsVerdictRound);

    /// <summary>What still failed in the state the pass left the project in; null when that is not known or its check passed.</summary>
    internal string? EndSignature =>
        StepEvents.LastOrDefault(runEvent => IsCheckedRound(runEvent) || IsUndoneRound(runEvent)) is { FailureClass: not "Passed" } last &&
        !string.IsNullOrWhiteSpace(last.FailureSignature)
            ? last.FailureSignature
            : null;

    /// <summary>
    /// The round that left the project as it was at the end of the pass, with what its check printed; null when that is not known or its
    /// check passed.
    /// </summary>
    internal (PlanRunEvent Round, string Output)? EndRound
    {
        get
        {
            if (EndSignature is not { } signature)
            {
                return null;
            }

            PlanRunEvent[] events = [.. StepEvents];
            int round = Array.FindLastIndex(events, runEvent => IsCheckedRound(runEvent) && runEvent.FailureSignature == signature);
            PlanRunEvent? check = round < 0 ? null : events.Skip(round)
                .FirstOrDefault(runEvent => runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed);
            return check is null ? null : (events[round], check.Detail);
        }
    }

    /// <summary>How many rounds in a row, counted back from the end of the pass, changed nothing.</summary>
    internal int IdleRoundsAtEnd => StepEvents.Where(IsCheckedRound).Reverse()
        .TakeWhile(round => round.FailureClass is nameof(FailureClass.Stall) or nameof(FailureClass.NoOp)).Count();

    /// <summary>Whether the step had to wait for a machine, or a machine failed under it.</summary>
    internal bool HadOutage => StepEvents.Any(runEvent =>
        runEvent.Kind == RunEventKind.Waiting || runEvent.FailureClass == nameof(FailureClass.Infra));

    /// <summary>Whether another step finished meanwhile, so the project is not what this pass started from.</summary>
    internal bool AnotherStepFinished => _events.Any(runEvent => runEvent.Kind == RunEventKind.StepDone && runEvent.StepId != _stepId);

    /// <summary>Whether the machine ran a model call or held the project in this pass.</summary>
    internal bool Used(string machine) => StepEvents.Where(IsCheckedRound).Any(round =>
        Same(round.ModelNode, machine) || Same(round.WorkspaceNode, machine));

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // A round without a number is a model call that never got as far as a check.
    private static bool IsCheckedRound(PlanRunEvent runEvent) =>
        runEvent.Kind == RunEventKind.RoundClassified && runEvent.Round is not null;

    // This event carries what failed at the best round, which the project was put back to.
    private static bool IsUndoneRound(PlanRunEvent runEvent) =>
        runEvent.Kind == RunEventKind.RoundRolledBack && runEvent.FailureClass == "RolledBack";
}
