namespace AgentFleet;

/// <summary>What the tool call invoker needs from the plan: its mode and store, the tools each phase allows, the plan tools and the step's tool-round limit.</summary>
internal sealed record FleetPlanCallPolicy(
    FleetPlanModeService PlanModeService,
    FleetPlanStore PlanStore,
    SwappableNameSet ReadOnlyTools,
    PlanTools PlanTools,
    int StepToolRounds)
{
    /// <summary>
    /// Where the tool-round limit is read from each time it is needed, so a change saved in Settings applies to the next model
    /// round without a restart. Null means <see cref="StepToolRounds"/>.
    /// </summary>
    public Func<int>? StepToolRoundsSource { get; init; }

    /// <summary>The tool-round limit in effect now.</summary>
    public int CurrentStepToolRounds => StepToolRoundsSource?.Invoke() ?? StepToolRounds;
}
