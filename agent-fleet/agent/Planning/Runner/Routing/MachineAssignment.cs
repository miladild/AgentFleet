namespace AgentFleet;

/// <summary>
/// Which machine runs a step: choosing, rerouting after a failure and waiting for one to come back; and copying a step's
/// work between the hub and a worker, trying again when the connection drops. It keeps no per-run state: it reads the
/// plan store and the services and clock it is given. The jobs are split across partial files: outage waits and model
/// reroutes (Outage, ModelRoute), choosing a retry or workspace machine (Retry, Workspace), reconnects (Reconnect), and
/// what counts as a transport failure (Failures).
/// </summary>
internal sealed partial class MachineAssignment
{
    private readonly FleetPlanStore _store;
    private readonly ILogger _logger;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunnerClock _clock;

    /// <summary>Creates the machine assignment over the plan store, the logger, the runner's services and its clock.</summary>
    public MachineAssignment(
        FleetPlanStore store,
        ILogger logger,
        PlanRunnerServices services,
        PlanRunnerClock clock)
    {
        _store = store;
        _logger = logger;
        _services = services;
        _clock = clock;
    }

    /// <summary>Caps a delay so it does not run past the plan's run deadline; past the deadline the delay is zero. A plan with no deadline keeps the requested delay.</summary>
    internal TimeSpan DelayWithinRunDeadline(PlanRecord plan, TimeSpan requested)
    {
        if (plan.RunDeadlineUtc is not { } deadline) return requested;
        TimeSpan remaining = deadline - _clock.UtcNow();
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;
        return requested > remaining ? remaining : requested;
    }

    /// <summary>Waits the given delay on the runner's clock.</summary>
    internal Task DelayBeforeRetryAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        _clock.DelayAsync(delay, cancellationToken);

    /// <summary>The machine that runs a step's model: a machine pinned to the step, else the hub in aggressive mode, else the workspace's machine.</summary>
    internal static string? ModelMachineFor(
        FleetMode? mode,
        string? explicitlyPinnedMachine,
        string? workspaceMachine,
        string? aggressiveHubMachine) =>
        explicitlyPinnedMachine ?? (mode == FleetMode.Aggressive ? aggressiveHubMachine : workspaceMachine);

    /// <summary>Formats a delay for the run log: whole minutes from one minute up, otherwise whole seconds.</summary>
    internal static string Duration(TimeSpan delay) =>
        delay.TotalMinutes >= 1 ? $"{delay.TotalMinutes:0} minute{(delay.TotalMinutes >= 1.5 ? "s" : string.Empty)}" : $"{delay.TotalSeconds:0} seconds";

    /// <summary>
    /// The pause before an infrastructure retry: 30 seconds, doubling (1, 2, 4 and 8 minutes), then 15 minutes at most. About
    /// 20 percent of jitter either way spreads the retries of several steps.
    /// </summary>
    internal static TimeSpan DefaultTransientDelay(int wait) =>
        TimeSpan.FromTicks(Math.Min(
            TimeSpan.FromMinutes(15).Ticks,
            (long)(TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, wait), 15 * 60)).Ticks * (0.8 + Random.Shared.NextDouble() * 0.4))));
}
