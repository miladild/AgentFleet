namespace AgentFleet;

/// <summary>Where a step stands on the repair ladder, read back from the run log so that a restart keeps it.</summary>
/// <param name="Rung">1 the requested tier, 2 the hub model in the same conversation, 3 a fresh conversation with a brief.</param>
/// <param name="RoundsInRung">Rounds on the current rung whose check ran and failed.</param>
/// <param name="RoundsTotal">Rounds of the step since the user last approved a retry.</param>
internal sealed record RepairPosition(int Rung, int RoundsInRung, int RoundsTotal);
