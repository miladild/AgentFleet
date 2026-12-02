namespace AgentFleet;

/// <summary>A command the update must see succeed on a machine: the command, the name of the step for the failure message, and an explanation to show instead when it fails.</summary>
internal sealed record RequiredRemoteStep(string Command, string What, string? Explanation);
