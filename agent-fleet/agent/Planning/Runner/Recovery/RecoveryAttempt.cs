namespace AgentFleet;

/// <summary>A step attempt whose interrupted worker edits are being recovered: the run-log event of its staging and the workspace baseline it was taken against.</summary>
internal sealed record RecoveryAttempt(PlanRecord Plan, PlanStep Step, int Attempt, PlanRunEvent Staged, WorkerWorkspaceBaseline Baseline);
