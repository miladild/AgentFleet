namespace AgentFleet;

/// <summary>
/// What a worker session connects to: the machine, its workspace configuration, the hub project folder it mirrors, and the longest a command may run.
/// </summary>
internal sealed record WorkerSessionSetup(string Machine, FleetWorkerWorkspaceConfig Config, string HubRoot, TimeSpan CommandTimeout);
