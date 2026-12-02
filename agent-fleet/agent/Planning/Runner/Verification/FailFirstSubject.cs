namespace AgentFleet;

// What the fail-first check runs on: the step attempt, the workspace the check ran in, and the snapshot of the project when the step started.
internal sealed record FailFirstSubject(StepAttemptSite Site, IWorkerWorkspaceSession Workspace, PlanTools.WorkSnapshot StepStart);
