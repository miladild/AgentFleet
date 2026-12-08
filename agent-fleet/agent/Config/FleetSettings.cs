namespace AgentFleet;

/// <summary>
/// The plan-run limits that the environment sets at startup. Each value is read once, when the backend starts, and
/// used as given. A value is used only when it parses as an integer (current culture, the same rules as int.TryParse
/// with no style or culture argument) and lies inside its range; a missing, blank, non-numeric, out-of-range, negative
/// or too-large value gives the default. Nothing is logged for these keys. The config file's "limits" block, when it sets
/// a value, wins over these (see PlanLimits.Resolve); the ranges are shared with it (see PlanLimitRanges).
/// </summary>
internal sealed record FleetSettings(int PlanStepToolRounds, int PlanStepMinutes, int PlanAttemptMinutes, int PlanRoundsPerRung)
{
    /// <summary>The default step clock, in minutes: four hours.</summary>
    public const int DefaultPlanStepMinutes = 240;

    /// <summary>The default longest model round, in minutes.</summary>
    public const int DefaultPlanAttemptMinutes = 30;

    /// <summary>The default number of rounds a step gets on each repair rung.</summary>
    public const int DefaultPlanRoundsPerRung = 3;

    /// <summary>The settings when the environment sets nothing: every limit at its built-in default.</summary>
    public static FleetSettings Defaults { get; } = new(PlanLimitRanges.ToolCallsPerRound.Default, PlanLimitRanges.StepMinutes.Default,
        PlanLimitRanges.AttemptMinutes.Default, PlanLimitRanges.RoundsPerStage.Default);

    /// <summary>The environment keys whose value was valid and used, so a log can say that a limit came from the environment.</summary>
    public IReadOnlySet<string> FromEnvironment { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Reads the limits. Each is read once.</summary>
    public static FleetSettings FromConfiguration(IConfiguration configuration)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        return new FleetSettings(
            // How many tool rounds one attempt at a plan step gets. Measured: a small worker wrote and ran the same test file for more
            // than ten minutes, and the hub once spent 34 rounds on one step. After the budget the model's turn ends and the step's own
            // check decides; a failure goes back into the same conversation as the next round (see the repair ladder in the plan runner).
            PlanStepToolRounds: ReadInt(configuration, PlanLimitRanges.ToolCallsPerRound, used),
            // How long one plan step may work (model calls and checks, not waiting for a machine) before it stops with what it tried.
            PlanStepMinutes: ReadInt(configuration, PlanLimitRanges.StepMinutes, used),
            // The longest one round of model work may run: a machine that makes 11 tokens a second needs most of 20 minutes to write a test file.
            PlanAttemptMinutes: ReadInt(configuration, PlanLimitRanges.AttemptMinutes, used),
            // How many rounds (model works, then the approved check runs) a step gets on each rung of the repair ladder before it
            // climbs to the next one.
            PlanRoundsPerRung: ReadInt(configuration, PlanLimitRanges.RoundsPerStage, used))
        {
            FromEnvironment = used
        };
    }

    /// <summary>The value the environment gave for a limit, or null when it gave none (or the limit has no environment variable).</summary>
    public int? EnvironmentValue(PlanLimitRange range) =>
        range.EnvironmentKey is { } key && FromEnvironment.Contains(key)
            ? range.Name switch
            {
                PlanLimitRanges.AttemptMinutesName => PlanAttemptMinutes,
                PlanLimitRanges.StepMinutesName => PlanStepMinutes,
                PlanLimitRanges.ToolCallsPerRoundName => PlanStepToolRounds,
                PlanLimitRanges.RoundsPerStageName => PlanRoundsPerRung,
                _ => null
            }
            : null;

    private static int ReadInt(IConfiguration configuration, PlanLimitRange range, HashSet<string> used)
    {
        string key = range.EnvironmentKey!;
        string? text = configuration[key];
        if (int.TryParse(text, out int value) && range.Contains(value))
        {
            used.Add(key);
            return value;
        }

        return range.Default;
    }
}
