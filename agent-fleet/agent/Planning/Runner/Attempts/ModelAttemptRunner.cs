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

    // The plan runner's shared core, and the collaborators the attempts use beyond it. Each member is held once, here.
    private readonly PlanRunnerCore _core;
    private readonly AttemptCollaborators _collaborators;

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
        _core = core;
        _collaborators = new AttemptCollaborators(contexts, hubMode, startingState, machines, frozenTests, environment, stuckLog,
            acceptance, typecheck, recovery);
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
        var request = new AttemptRequest(plan, step, attempt, lastFailure, tier, parallelGroup, workspaceOverride, modelMachineOverride,
            round, limit);
        var run = new AttemptRun(_core, _collaborators, request, cancellationToken);
        return await run.RunAsync();
    }
}
