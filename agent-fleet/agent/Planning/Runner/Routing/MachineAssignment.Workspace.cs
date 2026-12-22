namespace AgentFleet;

/// <summary>Picks the worker whose workspace a step runs in, borrowing the nearest tier when the requested tier has no workspace worker.</summary>
internal sealed partial class MachineAssignment
{
    /// <summary>
    /// Picks the worker whose workspace the step will run in: a ready worker of the requested tier first, then of the nearest
    /// tiers. Throws when no worker of any tier is ready, so the step waits for one.
    /// </summary>
    internal async Task<string> SelectWorkspaceMachineAsync(PlanRecord plan, PlanStep step, string tier, CancellationToken cancellationToken)
    {
        if (_services.Fleet is null || _services.Health is null)
        {
            throw new InvalidOperationException("Worker workspace unavailable: worker health is not configured.");
        }

        foreach ((string candidateTier, FleetNodeDefinition candidate) in WorkspaceOrder(tier))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((await _services.Health.GetNodeAsync(candidate.Name, cancellationToken, forceProbe: true)).Ready)
            {
                _store.AddEvent(plan.Id,
                    RunEvents.ForStep(step.Id, null, tier, RunEventKind.MachineSelected, WorkspaceSelectionDetail(tier, candidateTier, candidate.Name))
                        with { WorkspaceNode = candidate.Name });
                return candidate.Name;
            }
        }

        string reason = WorkspaceCandidates(tier).Length == 0
            ? $"no worker has a configured workspace for the {tier} tier"
            : $"no configured {tier} worker is ready";
        throw new InvalidOperationException($"Worker workspace unavailable: {reason} for step {step.Id} ({step.Title}).");
    }

    // A tier with no worker workspace at all (the hub never has one) borrows the nearest tier that has one. A tier
    // whose workers exist but are not ready is still refused, so the step waits for its own machine as before.
    private IEnumerable<(string Tier, FleetNodeDefinition Node)> WorkspaceOrder(string tier) => WorkspaceOrder(_services.Fleet!.Nodes, tier);

    /// <summary>
    /// The workers a step of the tier may stage its workspace on, in the order they are tried: the tier's own workers (a fallback
    /// first, then by name), or, for a tier that has none, those of the nearest tiers.
    /// </summary>
    /// <param name="nodes">The fleet's machines.</param>
    /// <param name="tier">The step's tier.</param>
    internal static IEnumerable<(string Tier, FleetNodeDefinition Node)> WorkspaceOrder(IReadOnlyList<FleetNodeDefinition> nodes, string tier)
    {
        string[] tiers = WorkerWorkspaceManager.HasOwnWorkspaceWorker(nodes, tier) ? [tier] : [tier, .. NearestTiersFirst(tier)];
        foreach (string candidateTier in tiers)
        {
            foreach (FleetNodeDefinition candidate in WorkspaceCandidates(nodes, candidateTier))
            {
                yield return (candidateTier, candidate);
            }
        }
    }

    private static string WorkspaceSelectionDetail(string tier, string candidateTier, string machine) =>
        candidateTier == tier
            ? $"Selected {machine}: its worker workspace is configured and ready; task tier remains {tier}."
            : $"Selected {machine}: no {tier} worker has a configured workspace, so the nearest tier ({candidateTier}) is used; task tier remains {tier}.";

    private FleetNodeDefinition[] WorkspaceCandidates(string tier) => WorkspaceCandidates(_services.Fleet!.Nodes, tier);

    private static FleetNodeDefinition[] WorkspaceCandidates(IReadOnlyList<FleetNodeDefinition> nodes, string tier) =>
        [.. nodes
            .Where(node => WorkerWorkspaceManager.IsWorkspaceWorker(node, tier))
            .OrderByDescending(node => node.Fallback)
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)];

    // The tiers above the requested one, nearest first, then the tiers below it, nearest first.
    private static string[] NearestTiersFirst(string tier)
    {
        string[] ascending = [FleetTiers.Light, FleetTiers.Standard, FleetTiers.Heavy];
        int index = Array.FindIndex(ascending, candidate => string.Equals(candidate, tier, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return [];
        return [.. ascending.Skip(index + 1), .. ascending.Take(index).Reverse()];
    }

    /// <summary>
    /// Whether a workspace selection failure says that no configured worker of the tier is ready right now. Such an attempt
    /// can be rerouted and tried again, rather than failed.
    /// </summary>
    internal static bool IsWorkerSelectionTemporarilyUnavailable(string message) =>
        message.Contains("worker is ready", StringComparison.OrdinalIgnoreCase) &&
        message.Contains("no configured", StringComparison.OrdinalIgnoreCase);
}
