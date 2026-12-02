namespace AgentFleet;

/// <summary>The outcome of one command tool run: whether it succeeded, the text it printed or the reason it failed, and how long it took.</summary>
internal sealed record CustomToolResult(bool Ok, string Output, long Milliseconds);
