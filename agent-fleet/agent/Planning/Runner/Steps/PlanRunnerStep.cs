namespace AgentFleet;

// One step from its first attempt to done, parked or blocked.
internal sealed partial class PlanRunner
{
    /// <summary>
    /// One step, as rounds in a conversation: the model works, the runner runs the approved check, and a failure goes back
    /// into the same conversation (a round) instead of starting a new one. Rounds stop paying off when a round changes
    /// nothing, the same failures come back with no file changed, or a rung's round budget is used: the step then climbs
    /// the repair ladder (see <see cref="RepairLadder"/>). An attempt is one conversation with a model; machine outages and
    /// other failures that give no verdict wait or reroute without using a round or an attempt.
    /// </summary>
    private async Task<bool> RunStepAsync(
        PlanRecord plan,
        PlanStep step,
        CancellationToken cancellationToken,
        int firstAttempt = 1,
        string? previousFailure = null,
        bool deferPlanBlock = false,
        string? initialModelOverride = null,
        string? initialWorkspaceOverride = null,
        IStepSession? continuingSession = null)
    {
        // The starting state is checked before the step writes into the project, and marked as stopped when the step stops.
        await _startingState.EnterStepAsync(plan, step, firstAttempt, cancellationToken);
        try
        {
            // The rounds of one step (the loop's state and phases are in StepRun), bracketed by the enter and leave of the starting state.
            return await new StepRun(this, plan, step, cancellationToken, firstAttempt, previousFailure, deferPlanBlock,
                initialModelOverride, initialWorkspaceOverride, continuingSession).RunAsync();
        }
        finally
        {
            _startingState.LeaveStep(plan.Id, step.Id);
        }
    }
}
