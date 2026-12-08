namespace AgentFleet;

/// <summary>
/// One step from its first attempt to done, parked or blocked. The step's loop is in the StepRunner.StepRun*.cs files and its
/// other parts in the remaining StepRunner*.cs files, so each concern stays in one place.
/// </summary>
internal sealed partial class StepRunner
{
    // The collaborators the step's parts share with the plan runner. This is the only copy the step runner keeps of them.
    private readonly StepRunCollaborators _collaborators;

    // Short names for the collaborators this class uses, each read once from the collaborators record.
    private IStepAgent Agent => _collaborators.Core.Agent;
    private HarnessOptions Harness => _collaborators.Core.Options.Harness;
    private FleetHealthMonitor? Health => _collaborators.Core.Services.Health;
    private PlanRunnerClock Clock => _collaborators.Core.Clock;
    private ILogger Logger => _collaborators.Core.Logger;
    private PlanRunnerOptions Options => _collaborators.Core.Options;
    private RunLimits Limits => _collaborators.Core.Limits;
    private IndependentReviewers Reviewers => _collaborators.Attempts.Reviewers;
    private PlanRunnerServices Services => _collaborators.Core.Services;
    private FleetPlanStore Store => _collaborators.Core.Store;
    private PlanWorkSnapshots Snapshots => _collaborators.Core.Tools.Snapshots;
    private StepStartingState StartingState => _collaborators.Records.StartingState;

    /// <summary>The step runner, built once by the plan runner's parts with the collaborators they share.</summary>
    public StepRunner(StepRunCollaborators collaborators)
    {
        _collaborators = collaborators;
    }

    /// <summary>
    /// One step, as rounds in a conversation: the model works, the runner runs the approved check, and a failure goes back
    /// into the same conversation (a round) instead of starting a new one. Rounds stop paying off when a round changes
    /// nothing, the same failures come back with no file changed, or a rung's round budget is used: the step then climbs
    /// the repair ladder (see <see cref="RepairLadder"/>). An attempt is one conversation with a model; machine outages and
    /// other failures that give no verdict wait or reroute without using a round or an attempt.
    /// </summary>
    public async Task<bool> RunAsync(PlanRecord plan, PlanStep step, CancellationToken cancellationToken, StepStart start)
    {
        // A step that starts again carries nothing over from its earlier run: no hung-check mark, no removed-file list, no recorded
        // whole-project outcome that a later step could take as its baseline.
        _collaborators.Verification.Acceptance.BeginStep(plan.Id, step.Id);
        _collaborators.Verification.Checks.BeginStep(plan.Id, step.Id);

        // The starting state is checked before the step writes into the project, and marked as stopped when the step stops.
        await StartingState.EnterStepAsync(plan, step, start.FirstAttempt, cancellationToken);
        try
        {
            // The rounds of one step (the loop's state and phases are in StepRun), bracketed by the enter and leave of the starting state.
            return await new StepRun(this, plan, step, cancellationToken, start).RunAsync();
        }
        finally
        {
            StartingState.LeaveStep(plan.Id, step.Id);
        }
    }
}
