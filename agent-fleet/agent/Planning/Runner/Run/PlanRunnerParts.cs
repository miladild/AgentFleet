namespace AgentFleet;

/// <summary>
/// The parts a plan runner is made of, built once from its core. The runner holds the parts it calls itself; the others
/// are reached through those. A part that holds state (the hub mode, the contexts, the stuck-step guard) is built once and
/// shared, so every part that needs it sees the same state.
/// </summary>
internal sealed record PlanRunnerParts(
    FleetPlanStore Store,
    ILogger Logger,
    PlanRunnerClock Clock,
    PlanRunnerServices Services,
    ChangedFilesLog ChangedFiles,
    InterruptedStepRecovery Recovery,
    RunLifecycle Lifecycle,
    StepRunner StepRunner,
    CheckHealer Healer,
    StepParking Parking,
    ParallelGroupRunner Parallel,
    RunEnds RunEnds,
    PlanRunContexts Contexts,
    StepBaselines Baselines)
{
    /// <summary>
    /// Builds the parts from the core. Each part that holds state is built once here and passed to every part that uses it, so they
    /// share one state.
    /// </summary>
    public static PlanRunnerParts Create(PlanRunnerCore core)
    {
        FleetPlanStore store = core.Store;
        ILogger logger = core.Logger;
        PlanRunnerOptions options = core.Options;
        PlanRunnerServices services = core.Services;
        PlanRunnerClock clock = core.Clock;
        PlanTools tools = core.Tools;

        var stuckGuard = new StuckStepGuard(options.Harness);
        var contexts = new PlanRunContexts(store, services.Recorder);
        var parking = new StepParking(core, contexts);
        var hubMode = new HubModeLog(store, services.Mode);
        var baselines = new StepBaselines(new StepBaselineStore(store.PlansDirectory, logger));
        var stuckLog = new StuckStepLog(store, logger, stuckGuard);
        var machines = new MachineAssignment(store, logger, services, clock);
        var acceptance = new StepAcceptance(core, baselines, new StepRoundLog(store));
        var startingState = new StepStartingState(core, baselines, acceptance.LeftoversDetail);
        var reviewers = new IndependentReviewers(services);
        var typecheck = new TypecheckAdvisor(store, tools.Commands, logger);
        var testRulings = new TestRulingCoordinator(core, baselines, reviewers);
        var frozenTests = new FrozenTestKeeper(store, tools.Commands, logger, options);
        var rounds = new RoundRecorder(store, services.Fleet);
        var unverified = new UnverifiedPass(store);
        var healer = new CheckHealer(core, parking);
        var environment = new EnvironmentRepairer(store, tools.Commands, options);
        var history = new StepHistory(baselines, startingState);
        var checks = new StepChecks(core, history, acceptance, machines,
            new CheckHelpers(unverified, typecheck, frozenTests, healer, environment));
        var changedFiles = new ChangedFilesLog(store, tools.Git, logger);
        var recovery = new InterruptedStepRecovery(core, history, new StepRecording(contexts, rounds, changedFiles), machines, parking);
        var modelAttempts = new ModelAttemptRunner(core, new ModelAttemptRunner.AttemptRunLog(contexts, hubMode, stuckLog),
            new ModelAttemptRunner.AttemptWorkspace(startingState, machines, frozenTests, environment),
            new ModelAttemptRunner.AttemptChecks(acceptance, typecheck, recovery));
        var stepRunner = new StepRunner(new StepRunCollaborators(core, new StepRecords(contexts, parking, startingState, baselines, rounds),
            new StepAttempts(modelAttempts, machines, reviewers, stuckLog), new StepVerification(checks, unverified, frozenTests, testRulings, acceptance)));
        var parallel = new ParallelGroupRunner(core, new ParallelGroupRunner.ParallelGroupStepRunners(stepRunner, modelAttempts),
            new ParallelGroupRunner.ParallelGroupSupport(startingState, machines, rounds, parking, contexts, baselines),
            healer, changedFiles);

        return new PlanRunnerParts(
            store,
            logger,
            clock,
            services,
            changedFiles,
            recovery,
            new RunLifecycle(store, hubMode, contexts, parking, options),
            stepRunner,
            healer,
            parking,
            parallel,
            new RunEnds(store, logger, baselines, stuckGuard, contexts, changedFiles, acceptance, checks),
            contexts,
            baselines);
    }
}
