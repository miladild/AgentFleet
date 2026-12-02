namespace AgentFleet;

/// <summary>What plan mode needs from the router: the read-only tool names, the test-first setting and the machines that take text.</summary>
internal sealed record PlanModeEnvironment(
    IReadOnlySet<string> ReadOnlyTools,
    TestFirstMode TestFirst,
    IReadOnlyList<FleetRouteTarget> TextTargets);
