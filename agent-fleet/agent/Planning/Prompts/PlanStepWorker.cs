namespace AgentFleet;

/// <summary>Where the step runs: in a worker's isolated workspace or on the hub, and the worker's machine and platform when it has one.</summary>
internal sealed record PlanStepWorker(bool InWorkspace = false, string? Machine = null, string? Platform = null);
