namespace AgentFleet;

/// <summary>What an event is attributed to: its task, actor, agent and machine, and whether it is pinned. Unset fields stay NULL.</summary>
internal sealed record FleetEventAttribution(
    string? TaskId = null,
    string? Actor = null,
    string? Agent = null,
    string? Node = null,
    bool Pinned = false);
