namespace AgentFleet;

/// <summary>Where a plan-run limit in effect came from.</summary>
internal static class PlanLimitSource
{
    /// <summary>The machine's own setting (only the attempt time limit has one).</summary>
    public const string Machine = "machine";

    /// <summary>The config file's fleet-wide "limits" block.</summary>
    public const string Fleet = "fleet";

    /// <summary>The environment variable of the limit.</summary>
    public const string Environment = "environment";

    /// <summary>The built-in default.</summary>
    public const string Default = "default";
}

/// <summary>One plan-run limit in effect: its value and where it came from (see <see cref="PlanLimitSource"/>).</summary>
internal sealed record PlanLimit(int Value, string Source)
{
    /// <summary>The value and its source, for a log line: "30 (default)".</summary>
    public override string ToString() => $"{Value} ({Source})";
}

/// <summary>
/// The fleet-wide plan-run limits in effect, each with its source. The order of precedence is the config file's "limits"
/// block, then the environment variable (the existing FLEET_PLAN_* settings), then the built-in default. A run reads them
/// when it starts, so a change saved in Settings applies to the next run without a restart; the attempt time limit can be
/// set per machine as well (see <see cref="AttemptLimitFor"/>), which is read when each attempt starts.
/// </summary>
internal sealed record PlanLimits(
    PlanLimit AttemptMinutes,
    PlanLimit StepMinutes,
    PlanLimit RunHours,
    PlanLimit ToolCallsPerRound,
    PlanLimit RoundsPerStage,
    PlanLimit AttemptsPerStep,
    PlanLimit ModelWaitMinutes)
{
    /// <summary>Every limit at its built-in default.</summary>
    public static PlanLimits Defaults { get; } = Resolve(null, FleetSettings.Defaults);

    /// <summary>The run time as a span.</summary>
    public TimeSpan RunDuration => TimeSpan.FromHours(RunHours.Value);

    /// <summary>
    /// The limits in effect: each one from the config block when it sets a value in range, else from the environment when
    /// that gave a valid value, else the built-in default. A config value out of range is ignored here; saving one is refused.
    /// </summary>
    /// <param name="config">The config file's limits block, or null when it has none.</param>
    /// <param name="environment">The limits the environment set at startup.</param>
    public static PlanLimits Resolve(FleetLimitsConfig? config, FleetSettings environment)
    {
        PlanLimit Pick(PlanLimitRange range) =>
            range.Of(config) is { } fromConfig && range.Contains(fromConfig)
                ? new PlanLimit(fromConfig, PlanLimitSource.Fleet)
                : environment.EnvironmentValue(range) is { } fromEnvironment
                    ? new PlanLimit(fromEnvironment, PlanLimitSource.Environment)
                    : new PlanLimit(range.Default, PlanLimitSource.Default);

        return new PlanLimits(
            Pick(PlanLimitRanges.AttemptMinutes),
            Pick(PlanLimitRanges.StepMinutes),
            Pick(PlanLimitRanges.RunHours),
            Pick(PlanLimitRanges.ToolCallsPerRound),
            Pick(PlanLimitRanges.RoundsPerStage),
            Pick(PlanLimitRanges.AttemptsPerStep),
            Pick(PlanLimitRanges.ModelWaitMinutes));
    }

    /// <summary>
    /// The attempt time limit for an attempt whose model runs on the given machine: the machine's own attemptMinutes when it
    /// sets one in range, else the fleet-wide limit with its source.
    /// </summary>
    /// <param name="machineMinutes">The machine's own attemptMinutes, or null when it sets none or no machine is known.</param>
    public PlanLimit AttemptLimitFor(int? machineMinutes) =>
        machineMinutes is { } minutes && PlanLimitRanges.AttemptMinutes.Contains(minutes)
            ? new PlanLimit(minutes, PlanLimitSource.Machine)
            : AttemptMinutes;

    /// <summary>The limit with the given JSON name (see <see cref="PlanLimitRanges"/>).</summary>
    public PlanLimit Named(string name) => name switch
    {
        PlanLimitRanges.AttemptMinutesName => AttemptMinutes,
        PlanLimitRanges.StepMinutesName => StepMinutes,
        PlanLimitRanges.RunHoursName => RunHours,
        PlanLimitRanges.ToolCallsPerRoundName => ToolCallsPerRound,
        PlanLimitRanges.RoundsPerStageName => RoundsPerStage,
        PlanLimitRanges.AttemptsPerStepName => AttemptsPerStep,
        PlanLimitRanges.ModelWaitMinutesName => ModelWaitMinutes,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a plan-run limit.")
    };

    /// <summary>The limits for a run log line: "attemptMinutes=30 (default), stepMinutes=240 (environment), ...".</summary>
    public string Describe() =>
        $"{PlanLimitRanges.AttemptMinutesName}={AttemptMinutes}, {PlanLimitRanges.StepMinutesName}={StepMinutes}, " +
        $"{PlanLimitRanges.RunHoursName}={RunHours}, {PlanLimitRanges.ToolCallsPerRoundName}={ToolCallsPerRound}, " +
        $"{PlanLimitRanges.RoundsPerStageName}={RoundsPerStage}, {PlanLimitRanges.AttemptsPerStepName}={AttemptsPerStep}, " +
        $"{PlanLimitRanges.ModelWaitMinutesName}={ModelWaitMinutes}";
}
