namespace AgentFleet;

/// <summary>When a chat tool call started waiting for the user, and when it is refused if nobody answers.</summary>
internal sealed record ApprovalWindow(DateTimeOffset RequestedAtUtc, DateTimeOffset ExpiresAtUtc);
