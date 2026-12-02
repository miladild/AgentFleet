using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The router for the configured machines, behind a client that can be swapped. Everything that saves the configuration
/// goes through here, so there is one record of which machines the live router was built from.
/// </summary>
internal sealed class ReloadableRouter
{
    private readonly Func<FleetConfig, IChatClient> _build;
    private readonly object _lock = new();
    private string _routed;

    /// <summary>Builds the first router from the configuration and records the machines it was built from.</summary>
    public ReloadableRouter(Func<FleetConfig, IChatClient> build, FleetConfig config)
    {
        _build = build;
        Client = new SwappableChatClient(build(config));
        _routed = FleetRoutingChatClient.Fingerprint(config);
    }

    /// <summary>The client that requests go through. Its inner router is replaced when the machines change.</summary>
    public SwappableChatClient Client { get; }

    /// <summary>Builds and swaps in a new router when the saved machines or triage model differ. True when it did.</summary>
    public bool ApplyIfMachinesChanged(FleetConfig saved)
    {
        lock (_lock)
        {
            string fingerprint = FleetRoutingChatClient.Fingerprint(saved);
            if (fingerprint == _routed)
            {
                return false;
            }

            Client.Swap(_build(saved));
            _routed = fingerprint;
            return true;
        }
    }
}
