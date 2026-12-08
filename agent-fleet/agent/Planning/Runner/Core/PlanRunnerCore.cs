namespace AgentFleet;

/// <summary>
/// The core collaborators of the plan runner that more than one of its parts uses: the store, the plan tools, the step agent,
/// the logger, the settings, the optional services and the clock. The runner builds one and hands it to the parts it creates.
/// </summary>
internal sealed record PlanRunnerCore(
    FleetPlanStore Store,
    PlanTools Tools,
    IStepAgent Agent,
    ILogger Logger,
    PlanRunnerOptions Options,
    PlanRunnerServices Services,
    PlanRunnerClock Clock)
{
    /// <summary>The plan-run limits of the current run, read when a run starts (see RunLimits). Shared by every copy of this record.</summary>
    public RunLimits Limits { get; } = new(Options, Services);
}
