namespace AgentFleet;

// One step from its first attempt to done, parked or blocked. The loop of a step is in StepRunner.StepRun*.cs; the rest of the
// step's parts are in the other StepRunner*.cs files.
internal sealed partial class StepRunner
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly IStepAgent _agent;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunnerClock _clock;
    // The durable context each plan's run writes into, and the calls to the context recorder.
    private readonly PlanRunContexts _contexts;
    // Parks and blocks steps and ends runs with stopped steps: see StepParking.
    private readonly StepParking _parking;
    // Executes one model attempt at a step: its machines, its model call and its publish (see ModelAttemptRunner).
    private readonly ModelAttemptRunner _modelAttempts;
    // A step's starting state and its files: recording, entering and leaving a step, the files it must create and its notes (see StepStartingState).
    private readonly StepStartingState _startingState;
    private readonly MachineAssignment _machines;
    // Each step's starting state (its files, their text, the files it must create and its work snapshot), kept on disk until the step is done.
    private readonly StepBaselines _baselines;
    private readonly StepAcceptance _acceptance;
    // The test rulings of this runner (see TestRulingCoordinator).
    private readonly TestRulingCoordinator _testRulings;
    // The test-first and frozen-test rules: the tests step's decision and the frozen test files (see FrozenTestKeeper).
    private readonly FrozenTestKeeper _frozenTests;
    // Classifies each round and writes the classification into the run log (see RoundRecorder).
    private readonly RoundRecorder _rounds;
    // Runs a step's check, with its fail-first check and its killed-check handling (see StepChecks).
    private readonly StepChecks _checks;
    // Whether a passed check proves anything, and why not (see UnverifiedPass).
    private readonly UnverifiedPass _unverified;
    // Passes each test-run result to the stuck-step guard and logs what it says (see StuckStepLog).
    private readonly StuckStepLog _stuckLog;
    // Chooses the independent model that reviews a step, and the files it is shown (see IndependentReviewers).
    private readonly IndependentReviewers _reviewers;

    /// <summary>
    /// The step runner. <paramref name="core"/> holds the store, tools, agent, logger, settings, optional services and clock it
    /// shares with the plan runner; the other parameters are the collaborators the step uses, each one shared with the runner.
    /// </summary>
    public StepRunner(
        PlanRunnerCore core,
        PlanRunContexts contexts,
        StepParking parking,
        ModelAttemptRunner modelAttempts,
        StepStartingState startingState,
        MachineAssignment machines,
        StepBaselines baselines,
        StepAcceptance acceptance,
        TestRulingCoordinator testRulings,
        FrozenTestKeeper frozenTests,
        RoundRecorder rounds,
        StepChecks checks,
        UnverifiedPass unverified,
        StuckStepLog stuckLog,
        IndependentReviewers reviewers)
    {
        _store = core.Store;
        _tools = core.Tools;
        _agent = core.Agent;
        _logger = core.Logger;
        _options = core.Options;
        _services = core.Services;
        _clock = core.Clock;
        _contexts = contexts;
        _parking = parking;
        _modelAttempts = modelAttempts;
        _startingState = startingState;
        _machines = machines;
        _baselines = baselines;
        _acceptance = acceptance;
        _testRulings = testRulings;
        _frozenTests = frozenTests;
        _rounds = rounds;
        _checks = checks;
        _unverified = unverified;
        _stuckLog = stuckLog;
        _reviewers = reviewers;
    }

    /// <summary>
    /// One step, as rounds in a conversation: the model works, the runner runs the approved check, and a failure goes back
    /// into the same conversation (a round) instead of starting a new one. Rounds stop paying off when a round changes
    /// nothing, the same failures come back with no file changed, or a rung's round budget is used: the step then climbs
    /// the repair ladder (see <see cref="RepairLadder"/>). An attempt is one conversation with a model; machine outages and
    /// other failures that give no verdict wait or reroute without using a round or an attempt.
    /// </summary>
    public async Task<bool> RunAsync(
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
