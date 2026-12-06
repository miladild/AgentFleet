namespace AgentFleet;

/// <summary>The kinds of entry in a plan's run log. Each constant is the text stored with the event.</summary>
internal static class RunEventKind
{
    /// <summary>The plan run started.</summary>
    public const string RunStarted = "run-started";

    /// <summary>The run went on again after a pause or a restart.</summary>
    public const string Resumed = "resumed";

    /// <summary>A model attempt at a step started.</summary>
    public const string AttemptStarted = "attempt-started";

    /// <summary>A model attempt at a step ended.</summary>
    public const string AttemptEnded = "attempt-ended";

    /// <summary>The step's verify command passed.</summary>
    public const string CheckPassed = "check-passed";

    /// <summary>The step's verify command failed.</summary>
    public const string CheckFailed = "check-failed";

    /// <summary>The model call for an attempt failed.</summary>
    public const string ModelFailed = "model-failed";

    /// <summary>An attempt ran past its time limit.</summary>
    public const string TimedOut = "attempt-timed-out";

    /// <summary>A step was marked done.</summary>
    public const string StepDone = "step-done";

    /// <summary>Every step is done, so the plan is done.</summary>
    public const string PlanDone = "plan-done";

    /// <summary>The plan is blocked until the user acts on it.</summary>
    public const string PlanBlocked = "plan-blocked";

    /// <summary>The run was stopped.</summary>
    public const string Stopped = "stopped";

    /// <summary>Files in the project changed during an attempt.</summary>
    public const string FilesChanged = "files-changed";

    /// <summary>Files that a test run left behind were removed.</summary>
    public const string LeftoversRemoved = "leftovers-removed";

    /// <summary>Removing the files a test run left behind was skipped; the event text gives the reason.</summary>
    public const string LeftoversSkipped = "leftovers-skipped";

    /// <summary>A group of steps that may run in parallel started.</summary>
    public const string ParallelStarted = "parallel-started";

    /// <summary>A parallel group could not run in parallel, so its steps run one after another.</summary>
    public const string ParallelFallback = "parallel-fallback";

    /// <summary>The run is waiting for something before it can go on.</summary>
    public const string Waiting = "waiting";

    /// <summary>Project files were put back from a snapshot or from git.</summary>
    public const string WorkRestored = "work-restored";

    /// <summary>The user skipped a step.</summary>
    public const string StepSkipped = "step-skipped";

    /// <summary>A machine was chosen to run a step.</summary>
    public const string MachineSelected = "machine-selected";

    /// <summary>Setting up the step's workspace failed.</summary>
    public const string WorkspaceFailed = "workspace-failed";

    /// <summary>The step's changed files were staged for a worker workspace.</summary>
    public const string WorkspaceStaged = "workspace-staged";

    /// <summary>A worker workspace's changes were synced back.</summary>
    public const string WorkspaceSynced = "workspace-synced";

    /// <summary>A step the worker could not fix was sent to the recovery route.</summary>
    public const string RecoveryRouted = "recovery-routed";

    /// <summary>The check over the whole project started.</summary>
    public const string FinalValidationStarted = "final-validation-started";

    /// <summary>The check over the whole project passed.</summary>
    public const string FinalValidationPassed = "final-validation-passed";

    /// <summary>The check over the whole project failed.</summary>
    public const string FinalValidationFailed = "final-validation-failed";

    /// <summary>Another run already holds this plan's run lease, so this run did not start.</summary>
    public const string RunLeaseBusy = "run-lease-busy";

    /// <summary>The run passed its deadline.</summary>
    public const string RunDeadlineExceeded = "run-deadline-exceeded";

    /// <summary>The user approved a retry of the plan.</summary>
    public const string RetryApproved = "retry-approved";

    /// <summary>A failed round was sorted into a failure class.</summary>
    public const string RoundClassified = "round-classified";

    /// <summary>The model endpoint answered its probe before an attempt.</summary>
    public const string InferenceProbePassed = "inference-probe-passed";

    /// <summary>The workspace was reconciled with the hub's copy.</summary>
    public const string WorkspaceReconciled = "workspace-reconciled";

    /// <summary>The repair ladder moved to another rung.</summary>
    public const string RungChanged = "rung-changed";

    /// <summary>A round was undone by restoring the earlier snapshot.</summary>
    public const string RoundRolledBack = "round-rolled-back";

    /// <summary>A step passed its time limit.</summary>
    public const string StepTimeLimit = "step-time-limit";

    /// <summary>The step's check command was repaired.</summary>
    public const string CheckHealed = "check-healed";

    /// <summary>The step's check command was audited.</summary>
    public const string CheckAudit = "check-audit";

    /// <summary>The fail-first check ran: the new tests had to fail before the change.</summary>
    public const string FailFirst = "fail-first";

    /// <summary>The test-first step ran its tests.</summary>
    public const string TestFirst = "test-first";

    /// <summary>A step was reviewed by a second opinion.</summary>
    public const string StepReview = "step-review";

    /// <summary>The project's environment was repaired.</summary>
    public const string EnvironmentRepaired = "environment-repaired";

    /// <summary>The model reported a blocker it could not get past.</summary>
    public const string BlockerReported = "blocker-reported";

    /// <summary>A step was parked: it is stuck and the rest of the run goes on without it.</summary>
    public const string StepParked = "step-parked";

    /// <summary>A step was retried from scratch.</summary>
    public const string StepRetried = "step-retried";

    /// <summary>The plan needs the user's attention before it can go on.</summary>
    public const string PlanNeedsAttention = "plan-needs-attention";

    /// <summary>The test files were frozen, so the steps cannot change them.</summary>
    public const string FrozenTests = "frozen-tests";

    /// <summary>A test was disputed as wrong.</summary>
    public const string TestDisputed = "test-disputed";

    /// <summary>A ruling was made on a disputed test.</summary>
    public const string TestRuling = "test-ruling";

    /// <summary>A note or a stop the stuck-step guard gave after the same time limit, crash or open handle came back again and again.</summary>
    public const string StuckGuard = "stuck-guard";

    /// <summary>The whole-file rewrite stage was ended before its rounds were used because a rule says another round cannot help.</summary>
    public const string RewriteEndedEarly = "rewrite-ended-early";

    /// <summary>A step's check was killed at the time limit, so its later rounds run it with a short limit per test.</summary>
    public const string CheckBounded = "check-bounded";
}
