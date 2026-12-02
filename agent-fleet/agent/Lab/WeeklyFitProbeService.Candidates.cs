namespace AgentFleet;

/// <summary>
/// Chooses which machines the weekly fit check measures next, leaving out the hub, vision machines and
/// OpenAI-compatible servers, and puts the machines measured longest ago first.
/// </summary>
internal sealed partial class WeeklyFitProbeService
{
    // Not measured here: the machine the backend runs on, the node the plans fall back to (the hub), a node named hub,
    // vision machines and OpenAI-compatible servers.
    private static bool IsWorker(FleetNodeDefinition node) =>
        !node.Vision && !node.Fallback &&
        !string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(node.Api, "openai", StringComparison.OrdinalIgnoreCase) &&
        OllamaAddress.TryGetRoot(node.OpenAiEndpoint.AbsoluteUri, out Uri root) &&
        !OllamaAddress.IsThisMachine(root);

    // Machines never measured come first, then the ones measured longest ago.
    private IReadOnlyList<FleetNodeDefinition> Candidates(DateTimeOffset nowUtc) => _options.Nodes
        .Where(IsWorker)
        .Select(node => (Node: node, LastMeasuredUtc: LastMeasuredUtc(node)))
        // A measurement dated after now cannot be trusted as recent (the clock was set back since), so the machine is measured again.
        .Where(item => item.LastMeasuredUtc is null || item.LastMeasuredUtc > nowUtc || nowUtc - item.LastMeasuredUtc.Value > MaximumAge)
        .OrderBy(item => item.LastMeasuredUtc.HasValue)
        .ThenBy(item => item.LastMeasuredUtc)
        .Select(item => item.Node)
        .ToArray();

    private DateTimeOffset? LastMeasuredUtc(FleetNodeDefinition node) =>
        _fitProbes.HistoryFor(node.Name, node.Model).Select(entry => (DateTimeOffset?)entry.WhenUtc).Max();

    private async Task<bool?> LoadedAsync(FleetNodeDefinition node, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            return await new FitProbe(_clients.CreateClient(FleetHealthMonitor.HttpClientName))
                .AnyModelLoadedAsync(node.OllamaRoot, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The machine did not answer in time. It is unknown, so the others are checked now and it is tried again later.
            return null;
        }
    }

    private WeeklyFitRegressionView? RegressionFor(FleetNodeDefinition node)
    {
        lock (_gate)
        {
            // A regression found for an earlier model says nothing about the model the machine runs now.
            return _state.Regressions.TryGetValue(node.Name, out WeeklyFitRegression? regression) && regression.Model == node.Model
                ? new WeeklyFitRegressionView(regression.Since, regression.Summary)
                : null;
        }
    }
}
