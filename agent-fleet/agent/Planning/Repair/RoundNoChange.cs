namespace AgentFleet;

/// <summary>Whether a failed round changed nothing that counts (no edit, or the same failures with no file changed), and the reason to show when it did not.</summary>
internal sealed record RoundNoChange(bool Occurred, string Why);
