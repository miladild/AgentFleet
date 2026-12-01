namespace AgentFleet;

/// <summary>What the runner undid after a round that left the step worse than its best round.</summary>
/// <param name="Round">The round that was undone.</param>
/// <param name="NewFailures">The failures that round brought that the best round did not have.</param>
/// <param name="Restored">The files put back as they were after the best round.</param>
internal sealed record RollbackNote(
    int Round,
    RoundScore Worse,
    int BestRound,
    RoundScore Best,
    IReadOnlyList<string> NewFailures,
    IReadOnlyList<string> Restored);
