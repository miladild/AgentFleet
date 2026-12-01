namespace AgentFleet;

// Which machine runs a step: choosing, rerouting after a failure and waiting for one to come back; and copying a step's
// work between the hub and a worker, trying again when the connection drops. It keeps no per-run state: it reads the
// plan store and the services and clock it is given. The jobs are split across partial files: outage waits and model
// reroutes (Outage, ModelRoute), choosing a retry or workspace machine (Retry, Workspace), reconnects (Reconnect), and
// what counts as a transport failure (Failures).
internal sealed partial class MachineAssignment
{
    private readonly FleetPlanStore _store;
    private readonly ILogger _logger;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunnerClock _clock;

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

    internal TimeSpan DelayWithinRunDeadline(PlanRecord plan, TimeSpan requested)
    {
        if (plan.RunDeadlineUtc is not { } deadline) return requested;
        TimeSpan remaining = deadline - _clock.UtcNow();
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;
        return requested > remaining ? remaining : requested;
    }

    internal Task DelayBeforeRetryAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        _clock.DelayAsync(delay, cancellationToken);

    internal static string? ModelMachineFor(
        FleetMode? mode,
        string? explicitlyPinnedMachine,
        string? workspaceMachine,
        string? aggressiveHubMachine) =>
        explicitlyPinnedMachine ?? (mode == FleetMode.Aggressive ? aggressiveHubMachine : workspaceMachine);

    internal static string Duration(TimeSpan delay) =>
        delay.TotalMinutes >= 1 ? $"{delay.TotalMinutes:0} minute{(delay.TotalMinutes >= 1.5 ? "s" : string.Empty)}" : $"{delay.TotalSeconds:0} seconds";

    // 30 s, 1, 2, 4 and 8 minutes, then every 15 minutes, with jitter to spread retries.
    internal static TimeSpan DefaultTransientDelay(int wait) =>
        TimeSpan.FromTicks(Math.Min(
            TimeSpan.FromMinutes(15).Ticks,
            (long)(TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, wait), 15 * 60)).Ticks * (0.8 + Random.Shared.NextDouble() * 0.4))));
}
