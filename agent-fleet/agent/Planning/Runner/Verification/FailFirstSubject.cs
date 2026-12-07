namespace AgentFleet;

/// <summary>
/// The inputs of the fail-first check: the step attempt, the workspace the check ran in, and the project snapshot
/// taken when the step started.
/// </summary>
internal sealed record FailFirstSubject(StepAttemptSite Site, IWorkerWorkspaceSession Workspace, PlanTools.WorkSnapshot StartSnapshot);
