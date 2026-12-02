namespace AgentFleet;

/// <summary>How a history cleanup runs: the age in days a chat must reach (null for no limit), whether it only previews, and whether the file is shrunk after.</summary>
internal sealed record ContextCleanupOptions(int? OlderThanDays, bool DryRun, bool Shrink = false);
