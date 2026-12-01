namespace AgentFleet;

// The collaborators of a step's loop, grouped by what they do. The plan runner's parts build them once; the step runner holds them.

/// <summary>The step's records: the plan run's context, the parking of steps, the starting state, the baselines and the round log.</summary>
internal sealed record StepRecords(
    PlanRunContexts Contexts,
    StepParking Parking,
    StepStartingState StartingState,
    StepBaselines Baselines,
    RoundRecorder Rounds);

/// <summary>The step's attempts: the model calls, the machines they are routed to, the second opinion and the stuck-step log.</summary>
internal sealed record StepAttempts(
    ModelAttemptRunner ModelAttempts,
    MachineAssignment Machines,
    IndependentReviewers Reviewers,
    StuckStepLog StuckLog);

/// <summary>The step's verification: the approved check, the unverified-pass rule, the frozen tests, the test rulings and the acceptance rules.</summary>
internal sealed record StepVerification(
    StepChecks Checks,
    UnverifiedPass Unverified,
    FrozenTestKeeper FrozenTests,
    TestRulingCoordinator TestRulings,
    StepAcceptance Acceptance);

/// <summary>What one step's loop uses: the plan runner's core collaborators, and the step's records, attempts and verification.</summary>
internal sealed record StepRunCollaborators(PlanRunnerCore Core, StepRecords Records, StepAttempts Attempts, StepVerification Verification);

/// <summary>One round of a step, where it stands: the plan and step it runs for, the attempt and tier, the model's answer, and the rung and round.</summary>
internal sealed record RoundAt(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, ModelAttemptResult Model, int Rung, int Round)
{
    // The run-log scope of the round, from the model's answer: its model node and the workspace's machine.
    public StepEventScope Scope => StepEventScope.Of(Plan, Step, Attempt, Tier, Model, Rung, Round);
}

/// <summary>The model and workspace machines a step is placed on when it starts, when a retry or a parallel group chose them.</summary>
internal readonly record struct StepPlacement(string? ModelOverride = null, string? WorkspaceOverride = null);

/// <summary>
/// Where a step's run starts: the attempt it resumes at, the failure it last had, whether its plan block is deferred, the open
/// conversation it continues, and the machines it is placed on.
/// </summary>
internal sealed record StepStart(int FirstAttempt = 1, string? PreviousFailure = null, bool DeferPlanBlock = false,
    IStepSession? ContinuingSession = null, StepPlacement Placement = default);
