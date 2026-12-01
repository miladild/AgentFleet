namespace AgentFleet;

// How a hub file that cannot be opened is tried again: the pause before each new attempt, and how each pause is taken.
// Production uses the defaults; tests replace both.
internal sealed record HubFileOpenRetry(IReadOnlyList<TimeSpan> Pauses, Action<TimeSpan> Sleep);
