namespace AgentFleet;

/// <summary>
/// The analysis part of the interrupted-step recovery: it reads the run log to tell what an interrupted attempt did before it stopped.
/// </summary>
internal sealed partial class InterruptedStepRecovery
{
    // The run log is the only record of an interrupted round's tool calls. The round is known to have made no changing call only
    // when its staging left the logged mark and no changing call was logged after that mark. A round without the mark is unknown
    // (it ran before this record existed, or it never got as far as staging) and stays blocked for a step not marked safe to replay.
    private static bool RoundMadeNoChangingCall(PlanRecord plan, PlanStep step, int attempt)
    {
        PlanRunEvent[] events = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Attempt == attempt)
            .ToArray();
        int mark = Array.FindLastIndex(events, runEvent => runEvent.Kind == ToolCallLogKinds.ToolLoggedEvent);
        return mark >= 0 && !events.Skip(mark + 1).Any(runEvent => runEvent.Kind == ToolCallLogKinds.ChangingToolEvent);
    }

    /// <summary>Whether the step already has an attempt in the run log, so that a further attempt is a retry.</summary>
    internal bool HasPriorAttempt(string planId, int stepId) =>
        _store.Get(planId)?.Events?.Any(runEvent =>
            runEvent.StepId == stepId && (runEvent.Kind is RunEventKind.AttemptStarted or RunEventKind.AttemptEnded)) == true;

    private static bool HasUnsyncedInterruptedWorkspace(PlanRecord plan, PlanStep step)
    {
        PlanRunEvent? latestWorkerAttempt = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.WorkspaceStaged)
            .OrderByDescending(runEvent => runEvent.AtUtc)
            .FirstOrDefault();
        if (latestWorkerAttempt is null || latestWorkerAttempt.Attempt is not { } attempt) return false;

        return !(plan.Events ?? []).Any(runEvent => runEvent.StepId == step.Id && runEvent.Attempt == attempt &&
            (runEvent.Kind is RunEventKind.WorkspaceSynced or RunEventKind.WorkspaceReconciled) &&
            runEvent.AtUtc >= latestWorkerAttempt.AtUtc);
    }

    private static bool HasInterruptedAttempt(PlanRecord plan, PlanStep step)
    {
        PlanRunEvent? latestAttempt = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.AttemptStarted)
            .OrderByDescending(runEvent => runEvent.AtUtc)
            .FirstOrDefault();
        if (latestAttempt is null) return false;
        PlanRunEvent[] attemptEvents = (plan.Events ?? []).Where(runEvent => runEvent.StepId == step.Id &&
            runEvent.Attempt == latestAttempt.Attempt).ToArray();
        if (!attemptEvents.Any(runEvent => runEvent.Kind == RunEventKind.WorkspaceStaged) &&
            attemptEvents.Any(runEvent => runEvent.Kind == RunEventKind.WorkspaceFailed)) return false;
        return !attemptEvents.Any(runEvent => runEvent.Kind == RunEventKind.StepDone);
    }
}
