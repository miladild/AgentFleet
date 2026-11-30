namespace AgentFleet;

internal enum HealKind { Healed, Park, Continue }

internal sealed record HealOutcome(HealKind Kind, string? Reason = null);
