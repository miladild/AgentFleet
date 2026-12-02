namespace AgentFleet;

/// <summary>How many checks an attempt's edit gate ran, edits it refused, edits it undid, and writes that failed.</summary>
internal sealed record EditCheckCounts(int Checks, int Refused, int Restored, int FailedWrites);
