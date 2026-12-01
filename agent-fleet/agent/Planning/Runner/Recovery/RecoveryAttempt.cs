namespace AgentFleet;

// A step attempt whose interrupted worker edits are being recovered: the step's run-log event of the staging and the workspace baseline it was taken against.
internal sealed record RecoveryAttempt(PlanRecord Plan, PlanStep Step, int Attempt, PlanRunEvent Staged, WorkerWorkspaceBaseline Baseline);
