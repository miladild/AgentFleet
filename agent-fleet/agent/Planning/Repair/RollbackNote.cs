namespace AgentFleet;

/// <summary>What the runner undid after a round that left the step worse than its best round.</summary>
/// <param name="Worse">The round that was undone, and how the project stood after it.</param>
/// <param name="Best">The best round the files were put back to, and how the project stood after it.</param>
/// <param name="NewFailures">The failures that round brought that the best round did not have.</param>
/// <param name="Restored">The files put back as they were after the best round.</param>
internal sealed record RollbackNote(
    ScoredRound Worse,
    ScoredRound Best,
    IReadOnlyList<string> NewFailures,
    IReadOnlyList<string> Restored);
