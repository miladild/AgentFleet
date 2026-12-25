namespace AgentFleet;

/// <summary>The time limit of one model attempt and where it came from (see <see cref="PlanLimitSource"/>).</summary>
internal sealed record AttemptTimeLimit(TimeSpan Duration, string Source)
{
    /// <summary>The limit for the attempt-started line: "Attempt time limit: 30 minutes (default).".</summary>
    public string Describe()
    {
        string amount = Duration.TotalMinutes >= 1 && Duration.TotalMinutes == Math.Floor(Duration.TotalMinutes)
            ? $"{Duration.TotalMinutes:0} minutes"
            : $"{Duration.TotalSeconds:0.###} seconds";
        return $"Attempt time limit: {amount} ({Source}).";
    }
}

/// <summary>
/// The plan-run limits the current run uses. The fleet-wide ones are read from <see cref="PlanRunnerServices.Limits"/> when a
/// run starts (<see cref="ReadForRun"/>), so a change saved in Settings applies to the next run without a restart, and stay the
/// same for the whole run. A machine's own attempt time is read when each attempt starts (<see cref="AttemptLimitFor"/>).
/// Without a source (a runner built with options only), the limits are the runner's own options, kept to the exact time spans given.
/// </summary>
internal sealed class RunLimits
{
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private PlanLimits _current;

    /// <summary>The limits of a runner with these options and services, read once now so they hold before the first run starts.</summary>
    public RunLimits(PlanRunnerOptions options, PlanRunnerServices services)
    {
        _options = options;
        _services = services;
        _current = Read();
    }

    /// <summary>The fleet-wide limits of the current run, each with its source.</summary>
    public PlanLimits Current => Volatile.Read(ref _current);

    /// <summary>The working time of a step.</summary>
    public TimeSpan StepClock => _services.Limits is null ? _options.StepClock : TimeSpan.FromMinutes(Current.StepMinutes.Value);

    /// <summary>The rounds a step gets on each rung of the repair ladder.</summary>
    public int RoundsPerRung => Current.RoundsPerStage.Value;

    /// <summary>The attempts a step gets before it is stopped (before any extra retry for a step that is getting closer).</summary>
    public int AttemptsPerStep => Current.AttemptsPerStep.Value;

    /// <summary>How long a step waits for its own model before it borrows another machine's.</summary>
    public TimeSpan ModelWait => TimeSpan.FromMinutes(Current.ModelWaitMinutes.Value);

    /// <summary>The run time an approved plan gets.</summary>
    public TimeSpan RunDuration => Current.RunDuration;

    /// <summary>The fleet-wide attempt time limit of the current run, before any machine's own setting.</summary>
    public TimeSpan FleetAttemptTimeout => _services.Limits is null ? _options.AttemptTimeout : TimeSpan.FromMinutes(Current.AttemptMinutes.Value);

    /// <summary>Reads the fleet-wide limits for a run that starts now, and returns them.</summary>
    public PlanLimits ReadForRun()
    {
        PlanLimits limits = Read();
        Volatile.Write(ref _current, limits);
        return limits;
    }

    /// <summary>
    /// The attempt time limit of an attempt whose model runs on the given machine, with its source: the machine's own setting
    /// (read now) when it has one in range, else the run's fleet-wide limit.
    /// </summary>
    public AttemptTimeLimit AttemptLimitFor(string? machine)
    {
        int? own = machine is not null ? _services.MachineAttemptMinutes?.Invoke(machine) : null;
        PlanLimit limit = Current.AttemptLimitFor(own);
        return limit.Source == PlanLimitSource.Machine
            ? new AttemptTimeLimit(TimeSpan.FromMinutes(limit.Value), limit.Source)
            : new AttemptTimeLimit(FleetAttemptTimeout, limit.Source);
    }

    // The source's limits, or the limits the options give when the runner has no source.
    private PlanLimits Read() => _services.Limits?.Invoke() ?? FromOptions(_options);

    // The options' own values: each one named as the default when it is the built-in default, else as a fleet-wide setting.
    private static PlanLimits FromOptions(PlanRunnerOptions options)
    {
        PlanLimits defaults = PlanLimits.Defaults;
        static PlanLimit Given(int value, PlanLimit fallback) =>
            value == fallback.Value ? fallback : new PlanLimit(value, PlanLimitSource.Fleet);
        static int Minutes(TimeSpan span) => (int)Math.Ceiling(span.TotalMinutes);

        return defaults with
        {
            AttemptMinutes = Given(Minutes(options.AttemptTimeout), defaults.AttemptMinutes),
            StepMinutes = Given(Minutes(options.StepClock), defaults.StepMinutes),
            RoundsPerStage = Given(options.RoundsPerRung, defaults.RoundsPerStage),
            AttemptsPerStep = Given(options.AttemptsPerStep, defaults.AttemptsPerStep)
        };
    }
}
