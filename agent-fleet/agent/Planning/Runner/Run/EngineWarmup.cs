namespace AgentFleet;

/// <summary>
/// Loads the model of each Junie Local or Strata machine a plan is about to use, when the plan's run starts. Such a server can unload its model
/// when it has been idle and loads it again on the next request, which takes tens of seconds on a 16 GB card; loading it while the
/// run sets up means the first step does not wait for it. It is only a head start: it never delays the run and never fails it, and a
/// machine that runs on another engine, is turned off, or already has its model loaded, loading or busy is left alone.
/// </summary>
internal static class EngineWarmup
{
    /// <summary>
    /// Starts the warm-up of the machines the plan will use and returns at once; nothing waits for it. A failure is logged as a
    /// warning and goes no further.
    /// </summary>
    /// <param name="services">The runner's collaborators: the fleet's machines, the health monitor and the hub mode.</param>
    /// <param name="plan">The plan whose run is starting, as it is after recovery.</param>
    /// <param name="logger">Where a failed warm-up is logged.</param>
    /// <param name="cancellationToken">Ends the warm-up with the run.</param>
    public static void Start(PlanRunnerServices services, PlanRecord plan, ILogger logger, CancellationToken cancellationToken) =>
        _ = Begin(services, plan, logger, cancellationToken);

    /// <summary>
    /// Starts the same warm-up as <see cref="Start"/> and gives its end as a task that never fails, so a test can wait for it.
    /// </summary>
    /// <param name="services">The runner's collaborators: the fleet's machines, the health monitor and the hub mode.</param>
    /// <param name="plan">The plan whose run is starting, as it is after recovery.</param>
    /// <param name="logger">Where a failed warm-up is logged.</param>
    /// <param name="cancellationToken">Ends the warm-up with the run.</param>
    internal static Task Begin(PlanRunnerServices services, PlanRecord plan, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            if (services.Health is not { } health)
            {
                return Task.CompletedTask;
            }

            return Task.WhenAll(TargetsOf(services, plan).Select(machine =>
                Task.Run(() => WarmAsync(health, machine, logger, cancellationToken), CancellationToken.None)));
        }
        catch (Exception exception)
        {
            // Choosing what to warm is a guess that must not cost the run anything.
            logger.LogWarning(exception, "Could not work out which machines to load ahead of plan {PlanId}.", plan.Id);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The Junie Local and Strata machines, not turned off, that the plan's steps still to run will use: for each such step the machine that runs
    /// its model, which is the one it is pinned to, else the hub in aggressive mode, else the first worker of its tier whose
    /// workspace it uses (see <see cref="MachineAssignment.ModelMachineFor"/>). The hub is not one of them in conservative mode,
    /// which keeps it free for the owner's own use of its graphics card.
    /// </summary>
    /// <param name="services">The runner's collaborators: the fleet's machines and the hub mode.</param>
    /// <param name="plan">The plan whose run is starting.</param>
    internal static IReadOnlyList<string> TargetsOf(PlanRunnerServices services, PlanRecord plan)
    {
        if (services.Fleet is not { } fleet)
        {
            return [];
        }

        IReadOnlyList<FleetNodeDefinition> nodes = fleet.Nodes;
        string? hub = nodes.FirstOrDefault(node => node.Fallback)?.Name;
        FleetMode? mode = services.Mode?.Mode;
        var targets = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PlanStep step in plan.Steps.Where(IsStillToRun))
        {
            string? workspaceMachine = MachineAssignment.WorkspaceOrder(nodes, step.Tier).Select(candidate => candidate.Node.Name).FirstOrDefault();
            if (MachineAssignment.ModelMachineFor(mode, step.Machine, workspaceMachine, hub) is { } machine)
            {
                targets.Add(machine);
            }
        }

        return [.. nodes.Where(node => node.ReportsActivity && !node.IsTurnedOff && targets.Contains(node.Name)).Select(node => node.Name)];
    }

    // A step the run will still work on: one that has not started, is running (a run that was cut short) or failed last time.
    // A done step is finished and a parked one waits for the user.
    private static bool IsStillToRun(PlanStep step) => step.Status is StepStatus.Pending or StepStatus.Running or StepStatus.Failed;

    private static async Task WarmAsync(FleetHealthMonitor health, string machine, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await health.WarmAsync(machine, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run ended or the backend is stopping: there is nothing left to load the model for.
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not load the model of {Machine} ahead of the plan's work.", machine);
        }
    }
}
