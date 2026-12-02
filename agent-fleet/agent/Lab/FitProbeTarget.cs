namespace AgentFleet;

/// <summary>The machine a fit measurement runs against: its node name, its model, its address and the normalized form of that address.</summary>
internal sealed record FitProbeTarget(string Node, string Model, Uri Root, string Address);
