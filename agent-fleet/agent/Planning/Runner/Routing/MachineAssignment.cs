namespace AgentFleet;

/// <summary>
/// Which machine runs a step: choosing, rerouting after a failure and waiting for one to come back; and copying a step's
/// work between the hub and a worker, trying again when the connection drops. It keeps no per-run state: it reads the
/// plan store and the services and clock it is given. The jobs are split across partial files: outage waits and model
/// reroutes (Outage, ModelRoute), the hub's or a borrowed model (Borrow), choosing a retry or workspace machine (Retry, Workspace), reconnects (Reconnect), and
/// what counts as a transport failure (Failures).
/// </summary>
internal sealed partial class MachineAssignment
{
    private readonly IPlanRunLog _store;
    private readonly ILogger _logger;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunnerClock _clock;
    private readonly RunLimits _limits;

    /// <summary>Creates the machine assignment over the plan store, the logger, the runner's services, its clock and the run's limits.</summary>
    public MachineAssignment(
        IPlanRunLog store,
        ILogger logger,
        PlanRunnerServices services,
        PlanRunnerClock clock,
        RunLimits limits)
    {
        _store = store;
        _logger = logger;
        _services = services;
        _clock = clock;
        _limits = limits;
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
}
