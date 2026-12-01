namespace AgentFleet;

internal static class RunEventKind
{
    public const string RunStarted = "run-started";
    public const string Resumed = "resumed";
    public const string AttemptStarted = "attempt-started";
    public const string AttemptEnded = "attempt-ended";
    public const string CheckPassed = "check-passed";
    public const string CheckFailed = "check-failed";
    public const string ModelFailed = "model-failed";
    public const string TimedOut = "attempt-timed-out";
    public const string StepDone = "step-done";
    public const string PlanDone = "plan-done";
    public const string PlanBlocked = "plan-blocked";
    public const string Stopped = "stopped";
    public const string FilesChanged = "files-changed";
    public const string LeftoversRemoved = "leftovers-removed";
    public const string LeftoversSkipped = "leftovers-skipped";
    public const string ParallelStarted = "parallel-started";
    public const string ParallelFallback = "parallel-fallback";
    public const string Waiting = "waiting";
    public const string WorkRestored = "work-restored";
    public const string StepSkipped = "step-skipped";
    public const string MachineSelected = "machine-selected";
    public const string WorkspaceFailed = "workspace-failed";
    public const string WorkspaceStaged = "workspace-staged";
    public const string WorkspaceSynced = "workspace-synced";
    public const string RecoveryRouted = "recovery-routed";
    public const string FinalValidationStarted = "final-validation-started";
    public const string FinalValidationPassed = "final-validation-passed";
    public const string FinalValidationFailed = "final-validation-failed";
    public const string RunLeaseBusy = "run-lease-busy";
    public const string RunDeadlineExceeded = "run-deadline-exceeded";
    public const string RetryApproved = "retry-approved";
    public const string RoundClassified = "round-classified";
    public const string InferenceProbePassed = "inference-probe-passed";
    public const string WorkspaceReconciled = "workspace-reconciled";
    public const string RungChanged = "rung-changed";
    public const string RoundRolledBack = "round-rolled-back";
    public const string StepTimeLimit = "step-time-limit";
    public const string CheckHealed = "check-healed";
    public const string CheckAudit = "check-audit";
    public const string FailFirst = "fail-first";
    public const string TestFirst = "test-first";
    public const string StepReview = "step-review";
    public const string EnvironmentRepaired = "environment-repaired";
    public const string BlockerReported = "blocker-reported";
    public const string StepParked = "step-parked";
    public const string StepRetried = "step-retried";
    public const string PlanNeedsAttention = "plan-needs-attention";
    public const string FrozenTests = "frozen-tests";
    public const string TestDisputed = "test-disputed";
    public const string TestRuling = "test-ruling";

    /// <summary>A note or a stop the stuck-step guard gave after the same time limit, crash or open handle came back again and again.</summary>
    public const string StuckGuard = "stuck-guard";
}
