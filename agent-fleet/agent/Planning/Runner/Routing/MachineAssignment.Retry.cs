namespace AgentFleet;

/// <summary>Picks the machine for a step's next automatic retry: one the step has not tried, then one it has tried other than the last.</summary>
internal sealed partial class MachineAssignment
{
    /// <summary>
    /// Chooses the machine for the next try of a step after a failure: a machine the step has not used, then one it has used
    /// (not the one the last attempt ran on). Returns the machine and a sentence for the run log saying why, or null when none is ready.
    /// </summary>
    internal async Task<(string? Machine, string Detail)> SelectRetryMachineAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        CancellationToken cancellationToken,
        bool modelRoute = false)
    {
        if (_services.Fleet is null || _services.Health is null)
        {
            return (null, $"No alternate machine could be checked; normal routing will retry at the requested {tier} tier.");
        }

        var request = new RetryRequest(plan, step, tier, modelRoute);
        PlanRunEvent[] history = RetryHistory(request);
        if (history.Length == 0)
        {
            return (null, $"The previous attempt did not reach a machine that can be identified; normal routing will retry at the requested {tier} tier.");
        }

        string? previous = RoutedNode(history[^1], modelRoute);
        FleetNodeDefinition[] candidates = RetryCandidates(request, history, _services.Fleet.Nodes, previous);
        foreach (FleetNodeDefinition candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsReadyForRetryAsync(request, candidate.Name, cancellationToken))
            {
                return (candidate.Name, MovedRetryDetail(candidate.Name, previous, tier));
            }
        }

        return (null, UnmovedRetryDetail(previous, candidates.Length == 0, tier));
    }

    /// <summary>The step's earlier attempts and rounds that name a machine for the route being chosen, oldest first.</summary>
    private PlanRunEvent[] RetryHistory(RetryRequest request) =>
        (_store.Get(request.Plan.Id)?.Events ?? [])
            .Where(runEvent => runEvent.StepId == request.Step.Id &&
                (runEvent.Kind is RunEventKind.AttemptStarted or RunEventKind.AttemptEnded or RunEventKind.ModelFailed or RunEventKind.WorkspaceFailed or RunEventKind.WorkspaceStaged or RunEventKind.WorkspaceSynced) &&
                !string.IsNullOrWhiteSpace(RoutedNode(runEvent, request.ModelRoute)))
            .ToArray();

    /// <summary>
    /// The text machines that may take the retry, in order: the ones the step has not tried, then the ones it has tried except
    /// the one the last attempt ran on. A workspace retry only considers machines that have a workspace of their own.
    /// </summary>
    private FleetNodeDefinition[] RetryCandidates(RetryRequest request, PlanRunEvent[] history, IEnumerable<FleetNodeDefinition> nodes, string? previous)
    {
        var tried = history.Select(runEvent => RoutedNode(runEvent, request.ModelRoute)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FleetNodeDefinition[] textNodes = nodes.Where(node => !node.Vision &&
            !string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase) &&
            (_services.Workers is null || request.ModelRoute || node.Workspace is not null) &&
            (_services.Workers is null || string.Equals(node.Tier, request.Tier, StringComparison.OrdinalIgnoreCase))).ToArray();
        FleetNodeDefinition[] untried = OrderRetryCandidates(textNodes.Where(node => !tried.Contains(node.Name)), request.Tier);
        FleetNodeDefinition[] retried = OrderRetryCandidates(
            textNodes.Where(node => tried.Contains(node.Name) && !string.Equals(node.Name, previous, StringComparison.OrdinalIgnoreCase)), request.Tier);
        return untried.Concat(retried)
            .DistinctBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Probes one candidate; a probe that fails to run counts as not ready and is logged.</summary>
    private async Task<bool> IsReadyForRetryAsync(RetryRequest request, string machine, CancellationToken cancellationToken)
    {
        try
        {
            return (await _services.Health!.GetNodeAsync(machine, cancellationToken, forceProbe: true,
                forceInferenceProbe: request.ModelRoute)).Ready;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not check retry machine {Machine} for plan {PlanId} step {StepId}.", machine, request.Plan.Id, request.Step.Id);
            return false;
        }
    }

    private static string MovedRetryDetail(string machine, string? previous, string tier)
    {
        string source = previous is null ? "the previous attempt" : $"{previous}'s previous attempt";
        return $"Automatic retry moved to {machine} after {source} did not complete successfully; the requested {tier} task tier is unchanged.";
    }

    private static string UnmovedRetryDetail(string? previous, bool noCandidates, string tier)
    {
        string unavailable = noCandidates
            ? "no different configured text machine exists"
            : "no different text machine is ready";
        string previousRoute = previous is null ? "the previous attempt" : previous;
        return $"Automatic retry could not move off {previousRoute}: {unavailable}. Normal routing will retry at the requested {tier} tier.";
    }

    /// <summary>The machine an event says ran the model (for a model route) or the workspace (otherwise), falling back to the node.</summary>
    private static string? RoutedNode(PlanRunEvent runEvent, bool modelRoute) =>
        modelRoute ? runEvent.ModelNode ?? runEvent.Node : runEvent.WorkspaceNode ?? runEvent.Node;

    private static FleetNodeDefinition[] OrderRetryCandidates(IEnumerable<FleetNodeDefinition> nodes, string tier) =>
        nodes.OrderByDescending(node => node.Fallback)
            .ThenByDescending(node => string.Equals(node.Tier, tier, StringComparison.OrdinalIgnoreCase))
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
