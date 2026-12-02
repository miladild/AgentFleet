namespace AgentFleet;

/// <summary>The details of a task recorded in a context: its kind, its status, its title and the task it belongs to, if any.</summary>
internal sealed record FleetTaskDetails(string Kind, string Status, string Title, string? ParentTaskId = null);
