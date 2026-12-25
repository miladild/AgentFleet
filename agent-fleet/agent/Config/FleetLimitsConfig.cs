namespace AgentFleet;

/// <summary>
/// The fleet-wide plan-run limits from the config file's "limits" block, as saved. Each value is optional: a missing (null)
/// value falls back to its environment variable when one exists and is valid, and otherwise to the built-in default (see
/// <see cref="PlanLimits.Resolve"/>). The ranges are in <see cref="PlanLimitRanges"/>.
/// </summary>
/// <param name="AttemptMinutes">The longest one model attempt (one round of model work) may run, in minutes. A machine may set its own.</param>
/// <param name="StepMinutes">The working time one step gets (model calls and checks, not waiting for a machine), in minutes.</param>
/// <param name="RunHours">How long an approved run may go on before its deadline, in hours. Set when the plan is approved.</param>
/// <param name="ToolCallsPerRound">How many rounds of tool calls one model attempt may make before its turn ends.</param>
/// <param name="RoundsPerStage">How many rounds a step gets on each stage of the repair ladder before it climbs to the next.</param>
/// <param name="AttemptsPerStep">How many attempts (conversations) a step gets before it is stopped, before any extra retries for a step that is getting closer.</param>
/// <param name="ModelWaitMinutes">How long a step waits for its own model to come back before it borrows another machine's model, in minutes.</param>
internal sealed record FleetLimitsConfig(
    int? AttemptMinutes = null,
    int? StepMinutes = null,
    int? RunHours = null,
    int? ToolCallsPerRound = null,
    int? RoundsPerStage = null,
    int? AttemptsPerStep = null,
    int? ModelWaitMinutes = null)
{
    /// <summary>The first value that lies outside its range, as a message for the user; null when every value is in range or missing.</summary>
    public string? Problem() =>
        PlanLimitRanges.All
            .Select(range => (range, value: range.Of(this)))
            .Where(pair => pair.value is { } given && !pair.range.Contains(given))
            .Select(pair => $"limits.{pair.range.Name} is {pair.value}: use {pair.range.Min} to {pair.range.Max} {pair.range.Unit}, or leave it out for the default.")
            .FirstOrDefault();
}

/// <summary>The allowed range and built-in default of one plan-run limit, and the environment variable that may set it.</summary>
/// <param name="Name">The limit's JSON name in the "limits" block.</param>
/// <param name="Min">The smallest allowed value.</param>
/// <param name="Max">The largest allowed value.</param>
/// <param name="Default">The built-in default.</param>
/// <param name="Unit">The unit, in plain words, for messages.</param>
/// <param name="EnvironmentKey">The environment variable that sets it when the config does not, or null when there is none.</param>
internal sealed record PlanLimitRange(string Name, int Min, int Max, int Default, string Unit, string? EnvironmentKey)
{
    /// <summary>Whether the value lies inside the range.</summary>
    public bool Contains(int value) => value >= Min && value <= Max;

    /// <summary>This limit's value in a saved limits block, or null when it is missing.</summary>
    public int? Of(FleetLimitsConfig? config) => config is null ? null : Name switch
    {
        PlanLimitRanges.AttemptMinutesName => config.AttemptMinutes,
        PlanLimitRanges.StepMinutesName => config.StepMinutes,
        PlanLimitRanges.RunHoursName => config.RunHours,
        PlanLimitRanges.ToolCallsPerRoundName => config.ToolCallsPerRound,
        PlanLimitRanges.RoundsPerStageName => config.RoundsPerStage,
        PlanLimitRanges.AttemptsPerStepName => config.AttemptsPerStep,
        PlanLimitRanges.ModelWaitMinutesName => config.ModelWaitMinutes,
        _ => null
    };
}

/// <summary>The ranges and defaults of the plan-run limits. The environment-backed ones are the ranges the backend has always read.</summary>
internal static class PlanLimitRanges
{
    /// <summary>The JSON name of the attempt time limit.</summary>
    public const string AttemptMinutesName = "attemptMinutes";

    /// <summary>The JSON name of the step working time.</summary>
    public const string StepMinutesName = "stepMinutes";

    /// <summary>The JSON name of the run time.</summary>
    public const string RunHoursName = "runHours";

    /// <summary>The JSON name of the tool-call rounds per attempt.</summary>
    public const string ToolCallsPerRoundName = "toolCallsPerRound";

    /// <summary>The JSON name of the rounds per repair stage.</summary>
    public const string RoundsPerStageName = "roundsPerStage";

    /// <summary>The JSON name of the attempts per step.</summary>
    public const string AttemptsPerStepName = "attemptsPerStep";

    /// <summary>The JSON name of the wait for a model that is gone.</summary>
    public const string ModelWaitMinutesName = "modelWaitMinutes";

    /// <summary>The longest one model attempt may run, in minutes: 5 to 240, default 30 (FLEET_PLAN_ATTEMPT_MINUTES).</summary>
    public static readonly PlanLimitRange AttemptMinutes = new(AttemptMinutesName, 5, 240, 30, "minutes", "FLEET_PLAN_ATTEMPT_MINUTES");

    /// <summary>The working time of one step, in minutes: 5 to 1440, default 240 (FLEET_PLAN_STEP_MINUTES).</summary>
    public static readonly PlanLimitRange StepMinutes = new(StepMinutesName, 5, 1440, 240, "minutes", "FLEET_PLAN_STEP_MINUTES");

    /// <summary>The run time of an approved plan, in hours: 1 to 48, default 8. No environment variable.</summary>
    public static readonly PlanLimitRange RunHours = new(RunHoursName, 1, 48, 8, "hours", null);

    /// <summary>The rounds of tool calls one attempt may make: 5 to 200, default 25 (FLEET_PLAN_STEP_TOOL_ROUNDS).</summary>
    public static readonly PlanLimitRange ToolCallsPerRound = new(ToolCallsPerRoundName, 5, 200, 25, "tool-call rounds", "FLEET_PLAN_STEP_TOOL_ROUNDS");

    /// <summary>The rounds a step gets on each repair stage: 1 to 10, default 3 (FLEET_PLAN_ROUNDS_PER_RUNG).</summary>
    public static readonly PlanLimitRange RoundsPerStage = new(RoundsPerStageName, 1, 10, 3, "rounds", "FLEET_PLAN_ROUNDS_PER_RUNG");

    /// <summary>The attempts a step gets: 1 to 10, default 3. No environment variable.</summary>
    public static readonly PlanLimitRange AttemptsPerStep = new(AttemptsPerStepName, 1, 10, 3, "attempts", null);

    /// <summary>The wait for a step's own model before another one is borrowed, in minutes: 1 to 1440, default 10. No environment variable.</summary>
    public static readonly PlanLimitRange ModelWaitMinutes = new(ModelWaitMinutesName, 1, 1440, 10, "minutes", null);

    /// <summary>Every limit, in the order they are listed in the config and the logs.</summary>
    public static readonly IReadOnlyList<PlanLimitRange> All = [AttemptMinutes, StepMinutes, RunHours, ToolCallsPerRound, RoundsPerStage, AttemptsPerStep, ModelWaitMinutes];
}
