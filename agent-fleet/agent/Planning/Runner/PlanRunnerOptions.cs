namespace AgentFleet;

/// <summary>
/// The plain settings of the plan runner: numbers, switches and time limits. The service objects it uses (store, tools, agent,
/// logger, recorders, notifiers and so on) are not settings and stay constructor arguments. The runner applies the same
/// defaults and clamps to these values as it always did; see <see cref="PlanRunner"/>'s constructor.
/// </summary>
internal sealed record PlanRunnerOptions
{
    /// <summary>
    /// The longest one model attempt (one round: its tool calls, not the check) may run. It is not what decides that a step is
    /// stuck, the ladder is: a slow machine, 11 tokens a second, needs 20 minutes for a round that writes a test file.
    /// </summary>
    public static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The most a step may work (its model calls and its checks, not the time it waits for a machine) before it stops with
    /// everything it tried. This is a backstop and not the rule: what stops a step that is not getting anywhere is the repair
    /// ladder (rounds that change nothing or do not improve climb a rung, and the last rung parks), and a step that is getting
    /// closer is never stopped for how long it has been at it. It used to be 45 minutes, which cut off slow machines while
    /// their code was partly right. A retry gives the step a fresh clock.
    /// </summary>
    public static readonly TimeSpan DefaultStepClock = TimeSpan.FromHours(4);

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
