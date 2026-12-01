namespace AgentFleet;

/// <summary>What the earlier rounds of a step left: the revert note for the last undo, and one line per earlier round, oldest first.</summary>
internal sealed record RepairHistory(RollbackNote? Reverted, IReadOnlyList<string> Tried);
