namespace AgentFleet;

/// <summary>
/// The optional settings of a plan runner: its options, its services and its clock. Each one that is not given is the default
/// of its record, so a runner built without a setup runs with the defaults.
/// </summary>
internal sealed record PlanRunnerSetup(PlanRunnerOptions? Options = null, PlanRunnerServices? Services = null, PlanRunnerClock? Clock = null);
