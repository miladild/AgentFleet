using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Who picks the machine for a chat while the routing model gives no answer, for example because the Ollama it runs on is switched off: a
/// light machine that is ready, with its own model. Without one every chat would go to the fallback machine for as long as that lasts. The
/// routing model is then left alone for a short while, so that not every chat waits for it to fail first.
/// </summary>
/// <param name="machines">The light machines that may pick, each with the client that asks its own model.</param>
/// <param name="health">Tells which of them is ready.</param>
/// <param name="time">The clock.</param>
internal sealed class TriageStandIn(IReadOnlyList<FleetRouteTarget> machines, FleetHealthMonitor health, TimeProvider? time = null) : IDisposable
{
    private static readonly TimeSpan LeaveAloneFor = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long _failedAtTicks;

    /// <summary>Whether the routing model failed so recently that it is not worth asking.</summary>
    public bool RoutingModelJustFailed => _time.GetUtcNow().UtcTicks - Volatile.Read(ref _failedAtTicks) < LeaveAloneFor.Ticks;

    /// <summary>Notes that the routing model gave no answer.</summary>
    public void RoutingModelFailed() => Volatile.Write(ref _failedAtTicks, _time.GetUtcNow().UtcTicks);

    /// <summary>
    /// Whether a machine may stand in: a light Ollama on another computer. A model on this computer could take the graphics card from the
    /// engine that needs it, and a one-model engine would have to change its model for the question.
    /// </summary>
    /// <param name="node">The machine.</param>
    public static bool CanBe(FleetNodeDefinition node) =>
        node.Tier == FleetTiers.Light && !node.Vision && !node.Fallback && node.IsOllama && !OllamaAddress.IsThisMachine(node.OllamaRoot);

    /// <summary>The first machine that is ready, or null when none is.</summary>
    /// <param name="cancellationToken">Cancels the health check.</param>
    public async Task<FleetRouteTarget?> PickAsync(CancellationToken cancellationToken)
    {
        foreach (FleetRouteTarget machine in machines)
        {
            if ((await health.GetNodeAsync(machine.Node.Name, cancellationToken)).Ready)
            {
                return machine;
            }
        }

        return null;
    }

    /// <summary>Closes the machines' clients.</summary>
    public void Dispose()
    {
        foreach (FleetRouteTarget machine in machines)
        {
            machine.Client.Dispose();
        }
    }
}
