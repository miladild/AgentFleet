namespace AgentFleet;

/// <summary>One check of a plan step: which attempt it was, whether it passed, what it printed, and the node it ran on.</summary>
internal sealed record CheckAttempt(int Attempt, bool Passed, string? Output, string? Node);
