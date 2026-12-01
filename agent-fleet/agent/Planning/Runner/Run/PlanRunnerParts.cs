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
        var parking = new StepParking(store, logger, services, clock, contexts, options);
        var hubMode = new HubModeLog(store, services.Mode);
        var baselines = new StepBaselines(new StepBaselineStore(store.PlansDirectory, logger));
        var stuckLog = new StuckStepLog(store, logger, stuckGuard);
        var machines = new MachineAssignment(store, logger, services, clock);
        var acceptance = new StepAcceptance(store, tools, options, logger, baselines, new StepRoundLog(store));
        var startingState = new StepStartingState(store, tools, logger, options, clock, baselines, acceptance);
        var reviewers = new IndependentReviewers(services);
        var typecheck = new TypecheckAdvisor(store, tools, logger);
        var testRulings = new TestRulingCoordinator(store, tools, core.Agent, logger, options, services, baselines, reviewers);
        var frozenTests = new FrozenTestKeeper(store, tools, logger, options);
        var rounds = new RoundRecorder(store, services.Fleet);
        var unverified = new UnverifiedPass(store);
        var healer = new CheckHealer(store, core.Agent, logger, options, services, parking);
        var environment = new EnvironmentRepairer(store, tools, options);
        var checks = new StepChecks(store, tools, logger, options, services, baselines, unverified, machines, acceptance,
            typecheck, frozenTests, healer, environment, startingState);
        var changedFiles = new ChangedFilesLog(store, tools, logger);
        var recovery = new InterruptedStepRecovery(store, tools, logger, options, services, contexts, machines, startingState,
            baselines, rounds, parking, changedFiles);
        var modelAttempts = new ModelAttemptRunner(core, contexts, hubMode, startingState, machines, frozenTests, environment, stuckLog,
            acceptance, typecheck, recovery);
        var stepRunner = new StepRunner(core, contexts, parking, modelAttempts, startingState, machines, baselines, acceptance,
            testRulings, frozenTests, rounds, checks, unverified, stuckLog, reviewers);
        var parallel = new ParallelGroupRunner(core, stepRunner, modelAttempts, startingState, machines, rounds, healer, parking,
            contexts, baselines, changedFiles);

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
            new RunEnds(store, logger, baselines, stuckGuard, contexts, changedFiles),
            contexts,
            baselines);
    }
}
