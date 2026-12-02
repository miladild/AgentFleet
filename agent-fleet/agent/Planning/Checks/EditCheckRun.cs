namespace AgentFleet;

/// <summary>The check that ran after an edit: what it printed and how long it took, in milliseconds.</summary>
internal sealed record EditCheckRun(string Output, long Milliseconds);
