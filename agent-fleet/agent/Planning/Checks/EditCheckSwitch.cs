namespace AgentFleet;

/// <summary>Whether an attempt's edit check was switched off, and why.</summary>
internal sealed record EditCheckSwitch(bool Disabled, string? DisabledReason);
