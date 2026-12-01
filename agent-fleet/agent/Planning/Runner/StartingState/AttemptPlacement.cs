namespace AgentFleet;

/// <summary>Where an attempt ran: the workspace machine, the model's machine, and the repair rung and round it was on, when known.</summary>
internal sealed record AttemptPlacement(string? Machine, string? ModelMachine, int? Rung, int? Round);
