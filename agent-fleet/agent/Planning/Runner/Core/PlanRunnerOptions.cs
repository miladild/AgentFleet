namespace AgentFleet;

/// <summary>
/// The plain settings of the plan runner: numbers, switches, time limits and the edit check and harness settings. The
/// defaults and clamps of each setting are applied here, when the record is built, so the runner reads each value as it
/// is held. The service objects it uses (store, tools, agent, logger, recorders, notifiers and so on) are not settings;
/// they are passed to the runner separately.
/// </summary>
internal sealed record PlanRunnerOptions
{
    /// <summary>The attempts a step gets to pass its check before the runner stops it, unless a setting gives another number.</summary>
    public const int DefaultAttemptsPerStep = 3;

    /// <summary>
    /// The longest one model attempt (one round: its tool calls, not the check) may run. It is not what decides that a step is
    /// stuck, the ladder is: a slow machine, 11 tokens a second, needs 20 minutes for a round that writes a test file.
    /// </summary>
    public static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromMinutes(FleetSettings.DefaultPlanAttemptMinutes);

    /// <summary>
    /// The most a step may work (its model calls and its checks, not the time it waits for a machine) before it stops with
    /// everything it tried. This is a backstop and not the rule: what stops a step that is not getting anywhere is the repair
    /// ladder (rounds that change nothing or do not improve climb a rung, and the last rung parks), and a step that is getting
    /// closer is never stopped for how long it has been at it. The limit is long enough that a slow machine whose code is partly
    /// right is not cut off. A retry gives the step a fresh clock.
    /// </summary>
    public static readonly TimeSpan DefaultStepClock = TimeSpan.FromMinutes(FleetSettings.DefaultPlanStepMinutes);

    /// <summary>
    /// The longest a model call may stay silent, with no tool call, before its round is counted as a failed round. The silence
    /// starts again at each tool call, so a round that keeps working is never cut short by it; the attempt timeout still bounds
    /// the round as a whole. Thirty minutes matches the attempt timeout: a worker that writes a large file in one reply is quiet
    /// for a long time, and a shorter silence would stop work that is going well.
    /// </summary>
    public static readonly TimeSpan DefaultStallLimit = TimeSpan.FromMinutes(30);

    /// <summary>After a silent call is asked to stop, how long it has to return before the runner stops waiting for it.</summary>
    public static readonly TimeSpan DefaultStallGrace = TimeSpan.FromMinutes(2);

    private int _roundsPerRung = RepairLadder.DefaultRoundsPerRung;
    private int _attemptsPerStep = DefaultAttemptsPerStep;
    private TimeSpan _stepClock = DefaultStepClock;

    /// <summary>The longest one model attempt may run. A value given is kept as it is.</summary>
    public TimeSpan AttemptTimeout { get; init; } = DefaultAttemptTimeout;

    /// <summary>The silence after which a model call counts as stalled. Tests shorten it; production uses <see cref="DefaultStallLimit"/>.</summary>
    public TimeSpan StallLimit { get; init; } = DefaultStallLimit;

    /// <summary>How long a silent call gets to return once it is asked to stop. Tests shorten it.</summary>
    public TimeSpan StallGrace { get; init; } = DefaultStallGrace;

    /// <summary>Rounds per rung of the repair ladder. A value below one is raised to one.</summary>
    public int RoundsPerRung
    {
        get => _roundsPerRung;
        init => _roundsPerRung = Math.Max(1, value);
    }

    /// <summary>
    /// The attempts a step gets before it is stopped, when the runner has no limits source (see RunLimits). A value below one
    /// is raised to one.
    /// </summary>
    public int AttemptsPerStep
    {
        get => _attemptsPerStep;
        init => _attemptsPerStep = Math.Max(1, value);
    }

    /// <summary>The step clock. A value that is not above zero is replaced by <see cref="DefaultStepClock"/>.</summary>
    public TimeSpan StepClock
    {
        get => _stepClock;
        init => _stepClock = value > TimeSpan.Zero ? value : DefaultStepClock;
    }

    /// <summary>Whether ordinary steps get the step guidance note.</summary>
    public bool StepGuidance { get; init; }

    /// <summary>The fail-first check mode.</summary>
    public FailFirstMode FailFirst { get; init; } = FailFirstMode.Off;

    /// <summary>The test-first mode.</summary>
    public TestFirstMode TestFirst { get; init; } = TestFirstMode.Off;

    /// <summary>The edit check settings. Defaults to a new set of default settings.</summary>
    public EditCheckSettings EditCheck { get; init; } = new();

    /// <summary>The repair-loop switches. Defaults to a new set of default switches.</summary>
    public HarnessOptions Harness { get; init; } = new();

    /// <summary>Whether the step is the tests step of test-first mode: a step of kind "tests" while test-first is on (see PlanTestsSteps).</summary>
    public bool IsTestFirstTestsStep(PlanStep step) => TestFirst == TestFirstMode.On && PlanTestsSteps.IsTestsKind(step);
}
