namespace AgentFleet;

// One model attempt: the conversation, its edit check and the check that follows. The attempt's state and phases are in
// ModelAttemptRunner.AttemptRun*.cs; this class holds the collaborators they use and runs one attempt.
internal sealed partial class ModelAttemptRunner
{
    // The tools that only read. Any other tool call, however small, counts as one that may have changed something.
    private static readonly HashSet<string> ReadOnlyTools = new(StringComparer.Ordinal)
    {
        "read_file", "list_directory", "find_files", "search_files", "project_overview", "get_plan", "search_context"
    };

    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly MachineAssignment _machines;
    private readonly StepAcceptance _acceptance;
    // Type-check advice for a failed check: the errors the typecheck script and the compiler print (see TypecheckAdvisor).
    private readonly TypecheckAdvisor _typecheck;
    // Recovers the steps a restart interrupted (see InterruptedStepRecovery).
    private readonly InterruptedStepRecovery _recovery;
    private readonly AttemptRunCollaborators _collaborators;

    /// <summary>
    /// The attempt runner. <paramref name="core"/> holds the store, tools, agent, logger, settings and optional services it
    /// shares with the plan runner; the other parameters are the collaborators the attempt uses, each one shared with the runner.
    /// </summary>
    public ModelAttemptRunner(
        PlanRunnerCore core,
        PlanRunContexts contexts,
        HubModeLog hubMode,
        StepStartingState startingState,
        MachineAssignment machines,
        FrozenTestKeeper frozenTests,
        EnvironmentRepairer environment,
        StuckStepLog stuckLog,
        StepAcceptance acceptance,
        TypecheckAdvisor typecheck,
        InterruptedStepRecovery recovery)
    {
        _store = core.Store;
        _tools = core.Tools;
        _logger = core.Logger;
        _options = core.Options;
        _services = core.Services;
        _machines = machines;
        _acceptance = acceptance;
        _typecheck = typecheck;
        _recovery = recovery;
        _collaborators = new AttemptRunCollaborators(core.Store, core.Tools, core.Agent, core.Logger, core.Options, core.Services,
            contexts, hubMode, startingState, machines, frozenTests, environment, stuckLog);
    }

    // The edit check runs the step's own check after each edit a worker model makes (see EditCheckGate). It needs a worker whose
    // files it can read and write as bytes, and a step with a check that may run. The test-first tests step writes tests that are allowed to
    // fail while they are written, so it is never checked this way.
    private EditCheckGate? CreateEditCheck(PlanRecord plan, PlanStep step, IWorkerWorkspaceSession worker)
    {
        if (!_options.EditCheck.Enabled || _options.IsTestFirstTestsStep(step) || string.IsNullOrWhiteSpace(step.Verify) ||
            PlanRunnerToolPolicy.CommandRefusal(step.Verify) is not null || worker is not IEditCheckFiles files)
        {
            return null;
        }

        string command = step.Verify!;
        return new EditCheckGate(files, cancellationToken => _tools.RunFrozenTestsAsync(plan, command, cancellationToken),
            output => RoundScore.Of(PlanFailure.FailureSignature(output), output),
            _typecheck.RenameDue(plan, step) ?_options.EditCheck.ForARename() : _options.EditCheck,
            line => _logger.LogInformation("Plan {PlanId} step {StepId}: edit check: {Line}", plan.Id, step.Id, line));
    }

    // Returns the summary for the attempt's event, or null when no gate was made. Called once per attempt (the gate is cleared).
    private async Task<string?> FinishEditCheckAsync(EditCheckGate? gate, PlanRecord plan, PlanStep step, int attempt)
    {
        if (gate is null) return null;
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        string text = summary.Describe();
        _logger.LogInformation("Plan {PlanId} step {StepId} attempt {Attempt}: edit check finished: {Summary}", plan.Id, step.Id, attempt, text);
        return $"Edit check: {text}";
    }

    /// <summary>Runs one model attempt at a step and returns its result. The attempt's state and phases are in AttemptRun.</summary>
    public async Task<ModelAttemptResult> RunAsync(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        string? lastFailure,
        string tier,
        bool parallelGroup,
        CancellationToken cancellationToken,
        string? workspaceOverride = null,
        string? modelMachineOverride = null,
        RoundContext? round = null,
        CallLimit? limit = null)
    {
        var run = new AttemptRun(this, _collaborators, plan, step, attempt, lastFailure, tier, parallelGroup, cancellationToken,
            workspaceOverride, modelMachineOverride, round, limit);
        return await run.RunAsync();
    }
}
