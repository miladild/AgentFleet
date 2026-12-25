namespace AgentFleet;

/// <summary>Why an attempt ends once its machines are chosen and before any model is called.</summary>
/// <param name="Reason">The reason the run log and the step's note give.</param>
/// <param name="NoModelCall">
/// Whether the router marks the result as ending before any model call, which parks the step at once. False lets a test check
/// that an early result the router does not mark is handled as an ordinary failed round.
/// </param>
internal sealed record EarlyAttemptEnd(string Reason, bool NoModelCall = true);

/// <summary>
/// The optional collaborators of the plan runner. A collaborator that is null is one the runner was not given and works
/// without. The sleep guard defaults to one that does nothing.
/// </summary>
internal sealed record PlanRunnerServices
{
    /// <summary>The fleet settings: the machines and their network timeout.</summary>
    public FleetOptions? Fleet { get; init; }

    /// <summary>The health monitor that says whether a machine is ready.</summary>
    public FleetHealthMonitor? Health { get; init; }

    /// <summary>Writes the run's start, checks, finished and blocked steps into the plan's durable context.</summary>
    public PlanContextRecorder? Recorder { get; init; }

    /// <summary>Tags a step's model requests with that context, and knows which machine answered the last one.</summary>
    public FleetContextJournal? Journal { get; init; }

    /// <summary>Keeps the computer awake while a plan runs.</summary>
    public ISleepGuard SleepGuard { get; init; } = NoSleepGuard.Instance;

    /// <summary>Copies a step's files to a worker machine and back.</summary>
    public IWorkerWorkspaceManager? Workers { get; init; }

    /// <summary>The hub mode, which decides whether a plan step may use the hub.</summary>
    public FleetModeService? Mode { get; init; }

    /// <summary>Sends a message when a plan needs the user or has ended.</summary>
    public IPlanNotifier? Notifier { get; init; }

    /// <summary>Stops the model fit tests in progress when a plan starts; the argument is the reason shown to the user.</summary>
    public Action<string>? CancelFitProbes { get; init; }

    /// <summary>
    /// The plan.testWriterNode setting ("auto", "step" or a node name), read each time it is needed. Null, or a null answer, means
    /// the setting is not there and FleetPlanConfig.DefaultTestWriter applies (see TestWriterChoice).
    /// </summary>
    public Func<string?>? TestWriterNode { get; init; }

    /// <summary>The plan.heavyStepsOnHub setting, read each time a step starts. Null means off.</summary>
    public Func<bool>? HeavyStepsOnHub { get; init; }

    /// <summary>The fleet-wide plan-run limits, read when a run starts. Null means the runner's own options (see RunLimits).</summary>
    public Func<PlanLimits>? Limits { get; init; }

    /// <summary>A machine's own attempt time limit in minutes, read when an attempt starts; null when the machine sets none.</summary>
    public Func<string, int?>? MachineAttemptMinutes { get; init; }

    /// <summary>
    /// How to end an attempt once its machines are chosen and before any model is called, or null to go on. The runner sets
    /// none; it lets a test drive the path an attempt takes when its route cannot reach a model.
    /// </summary>
    internal Func<PlanStep, EarlyAttemptEnd?>? EndBeforeModelCall { get; init; }

    /// <summary>The name of the hub, or null when the fleet has none.</summary>
    internal string? HubName => Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;

    /// <summary>Whether a step may use the hub for a rescue: its recovery scope allows it, and the hub mode, when one is set, is Aggressive.</summary>
    internal bool AllowsHubRescue(PlanRecord plan, PlanStep step) =>
        PlanRecoveryScope.AllowsHubRescue(plan, step) && (Mode is null || Mode.Mode == FleetMode.Aggressive);

    /// <summary>
    /// Whether the hub may take its one last try at writing a step, after the workers have used up all of theirs or a
    /// worker's model has been gone for too long (see MachineAssignment.BorrowModelAsync). Apart from HubWrites this is the only
    /// help the hub gives in Conservative mode; in Aggressive mode it helps earlier (see AllowsHubRescue). A worker-only step and a
    /// tests step never get it.
    /// </summary>
    internal bool AllowsHubLastTry(PlanRecord plan, PlanStep step) =>
        Mode?.Mode == FleetMode.Conservative && PlanRecoveryScope.AllowsHubRescue(plan, step) && !PlanTestsSteps.IsTestsKind(step) &&
        HubName is not null && Health is not null;

    /// <summary>
    /// Whether the hub's model writes this step in Conservative mode while its files stay on a worker: plan.heavyStepsOnHub is on, and the
    /// step is a heavy one that is pinned to no machine and may have the hub's help (see AllowsHubLastTry).
    /// </summary>
    internal bool HubWrites(PlanRecord plan, PlanStep step) =>
        HeavyStepsOnHub?.Invoke() == true && step.Machine is null &&
        string.Equals(step.Tier, FleetTiers.Heavy, StringComparison.OrdinalIgnoreCase) && AllowsHubLastTry(plan, step);

    /// <summary>Whether the hub's model reads the tests of a tests step in Conservative mode before they are fixed: plan.heavyStepsOnHub is on.</summary>
    internal bool HubReadsTests(PlanRecord plan, PlanStep step) =>
        HeavyStepsOnHub?.Invoke() == true && Mode?.Mode == FleetMode.Conservative && PlanRecoveryScope.AllowsHubRescue(plan, step);

    /// <summary>
    /// The configured context window of a machine, or of the smallest machine of the tier while none is chosen yet. Null when no
    /// window is set for it.
    /// </summary>
    internal int? ContextWindowOf(string? node, string tier) =>
        Fleet?.Nodes
            .Where(candidate => node is null
                ? !candidate.Vision && string.Equals(candidate.Tier, tier, StringComparison.OrdinalIgnoreCase)
                : string.Equals(candidate.Name, node, StringComparison.OrdinalIgnoreCase))
            .Min(candidate => candidate.ContextLength);

    /// <summary>Whether a context window is small enough to shorten what a model is sent (see MachineProfile.SmallWindow).</summary>
    internal static bool SmallWindow(int? window) => window is { } tokens && tokens <= MachineProfile.SmallWindow;

    /// <summary>The reason to log when the hub is not used now because the hub mode is Conservative; null otherwise.</summary>
    internal string? HubModeDeclineReason(PlanRecord plan, PlanStep step) =>
        PlanRecoveryScope.AllowsHubRescue(plan, step) && Mode?.Mode == FleetMode.Conservative
            ? "Hub mode is Conservative, so the hub only gets one last try at writing a step, after the workers have used up their tries."
            : null;
}
