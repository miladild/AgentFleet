namespace AgentFleet;

/// <summary>The score the edit gate last measured and whether a check had run, as they stood before an edit (put back when the edit is undone).</summary>
internal sealed record LastCheckState(RoundScore? Score, bool Checked);
