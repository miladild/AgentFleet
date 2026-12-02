namespace AgentFleet.Tests;

/// <summary>The worker node records the runner tests share.</summary>
internal static class WorkerNodes
{
    /// <summary>
    /// A worker node that is reachable at its own example host, runs the test model and is in the standard tier.
    /// The name and tier can be changed, and a context length can be set.
    /// </summary>
    internal static FleetNodeConfig Worker(string name = "worker-a", string tier = "standard", int? contextLength = null) =>
        new(name, $"http://{name}.example.test/v1", "m", "worker", tier, ContextLength: contextLength);
}
