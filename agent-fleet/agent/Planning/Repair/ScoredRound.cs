namespace AgentFleet;

/// <summary>A round of the step and how the project stood after it.</summary>
internal sealed record ScoredRound(int Round, RoundScore Score);
