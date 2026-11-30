namespace AgentFleet;

/// <summary>
/// The plain settings of the plan runner: numbers, switches and time limits. The service objects it uses (store, tools, agent,
/// logger, recorders, notifiers and so on) are not settings and stay constructor arguments. The runner applies the same
/// defaults and clamps to these values as it always did; see <see cref="PlanRunner"/>'s constructor.
/// </summary>
internal sealed record PlanRunnerOptions
{
    /// <summary>The longest one model attempt may run. Null means the runner's default attempt timeout.</summary>
    public TimeSpan? AttemptTimeout { get; init; }

    /// <summary>Rounds per rung of the repair ladder. Values below one are raised to one.</summary>
    public int RoundsPerRung { get; init; } = RepairLadder.DefaultRoundsPerRung;

    /// <summary>The step clock. Null, or a value that is not above zero, means the runner's default step clock.</summary>
    public TimeSpan? StepClock { get; init; }

    /// <summary>Whether ordinary steps get the step guidance note.</summary>
    public bool StepGuidance { get; init; }

    /// <summary>The fail-first check mode.</summary>
    public FailFirstMode FailFirst { get; init; } = FailFirstMode.Off;

    /// <summary>The test-first mode.</summary>
    public TestFirstMode TestFirst { get; init; } = TestFirstMode.Off;

    /// <summary>The edit check settings. Null means the default settings.</summary>
    public EditCheckSettings? EditCheck { get; init; }

    /// <summary>The repair-loop switches. Null means the default switches.</summary>
    public HarnessOptions? Harness { get; init; }
}
