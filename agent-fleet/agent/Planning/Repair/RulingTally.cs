namespace AgentFleet;

/// <summary>How many rulings a step already had, and how many ruler calls ended in no usable answer or a refused correction.</summary>
internal sealed record RulingTally(int RulingsMade, int UnresolvedAsks);
