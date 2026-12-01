using System.Diagnostics;

namespace AgentFleet;

// Running a step's check on what one round did.
internal sealed partial class StepChecks
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly StepBaselines _baselines;
    private readonly UnverifiedPass _unverified;
    private readonly MachineAssignment _machines;
    private readonly StepAcceptance _acceptance;
    private readonly TypecheckAdvisor _typecheck;
    private readonly FrozenTestKeeper _frozenTests;
    private readonly CheckHealer _healer;
    private readonly EnvironmentRepairer _environment;
    private readonly StepStartingState _startingState;

    public StepChecks(
        FleetPlanStore store,
        PlanTools tools,
        ILogger logger,
        PlanRunnerOptions options,
        PlanRunnerServices services,
        StepBaselines baselines,
        UnverifiedPass unverified,
        MachineAssignment machines,
        StepAcceptance acceptance,
        TypecheckAdvisor typecheck,
        FrozenTestKeeper frozenTests,
        CheckHealer healer,
        EnvironmentRepairer environment,
        StepStartingState startingState)
    {
        _store = store;
        _tools = tools;
        _logger = logger;
        _options = options;
        _services = services;
        _baselines = baselines;
        _unverified = unverified;
        _machines = machines;
        _acceptance = acceptance;
        _typecheck = typecheck;
        _frozenTests = frozenTests;
        _healer = healer;
        _environment = environment;
        _startingState = startingState;
    }

    /// <summary>One round's check: the step it runs for, the attempt and its place in the ladder, and the model attempt whose workspace it runs in.</summary>
    private sealed record RoundCheck(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, int Rung, int Round, ModelAttemptResult Model,
        bool IsFinalValidation)
    {
        public StepEventScope Scope => StepEventScope.Of(Plan, Step, Attempt, Tier, Model, Rung, Round);
    }

    // What a round's check has produced so far: the plan and step as the check leaves them, and the notes and results that become the CheckedRound.
    private sealed class CheckOutcome(RoundCheck check)
    {
        public PlanRecord Plan { get; set; } = check.Plan;
        public PlanStep Step { get; set; } = check.Step;
        public StepCompletion Result { get; set; } = new(false, string.Empty);
        public StepCompletion? CheckResult { get; set; }
        public string? CheckNote { get; set; }
        public string? ParkReason { get; set; }
        public FailFirstResult? FailFirst { get; set; }
        public StepAcceptance.FinalCheckFailure? FinalCheckFailure { get; set; }
        public string? TypecheckNote { get; set; }
        public bool TimedOut { get; set; }
        // How long the check ran: the check's run-log event records it.
        public Stopwatch Clock { get; } = new();
    }

    /// <summary>
    /// Runs the step's check on what a round did, in the workspace the round ran in, and gives that workspace up: the
    /// frozen tests are put back first, the work is synced to the hub afterwards, and a check that throws is a failure.
    /// </summary>
    internal async Task<CheckedRound> CheckRoundAsync(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model,
        int rung, int round, bool isFinalValidation, List<string> restoredNow, CancellationToken cancellationToken)
    {
        var check = new RoundCheck(plan, step, attempt, tier, rung, round, model, isFinalValidation);
        var outcome = new CheckOutcome(check);
        try
        {
            using IDisposable? workerScope = model.Workspace?.Enter();
            if (isFinalValidation)
            {
                AnnounceFinalValidation(check);
            }

            using Activity? checkActivity = FleetTelemetry.StartPlanCheck(plan.Id, step.Id, attempt, round, rung, model.Machine, model.ModelNode);
            await RestoreRoundFrozenTestsAsync(plan, model, restoredNow, cancellationToken);
            await RunRoundCheckAsync(outcome, check, cancellationToken);
            await RefuseFrozenTestChangesAsync(outcome, check, restoredNow, cancellationToken);
            await JudgeRunAsync(outcome, check, cancellationToken);
            await SyncWorkspaceAsync(outcome, check, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && model.Workspace is not null)
        {
            (string failure, outcome.TimedOut) = await DescribeWorkerCheckExceptionAsync(outcome.Plan, outcome.Step, attempt, tier, model,
                model.Workspace, exception, cancellationToken);
            outcome.Result = new StepCompletion(false, failure, failure);
            outcome.CheckResult = outcome.Result;
        }
        catch (FrozenTestsUnrestorableException exception) when (model.Workspace is null)
        {
            // A hub round whose fixed test cannot be put back fails at once: the check would otherwise judge the wrong test.
            _logger.LogWarning("Plan {PlanId} step {StepId}: {Message}", plan.Id, step.Id, exception.Message);
            outcome.Result = new StepCompletion(false, exception.Message, exception.Message);
        }
        finally
        {
            // A check that threw (a timed-out command, a lost connection) still has its time stopped here.
            outcome.Clock.Stop();
            model.Workspace?.Dispose();
        }

        return new CheckedRound(outcome.Result, outcome.CheckResult, outcome.CheckNote, outcome.ParkReason, outcome.FailFirst,
            outcome.FinalCheckFailure, outcome.TypecheckNote, outcome.TimedOut, outcome.Clock.Elapsed.TotalSeconds, outcome.Plan, outcome.Step);
    }

    private void AnnounceFinalValidation(RoundCheck check)
    {
        string snapshot = check.Model.Workspace?.SnapshotId() ?? "unavailable";
        _store.AddEvent(check.Scope.PlanId, check.Scope.Event(RunEventKind.FinalValidationStarted,
                $"Runner is executing the approved final check: `{check.Step.Verify}` on source snapshot `{snapshot}`.")
            with { Node = RunText.ViaNode(check.Model.Summary) });
    }

    // The frozen tests go back into the workspace the round ran in, or into the hub copy when the round had no workspace.
    private async Task RestoreRoundFrozenTestsAsync(PlanRecord plan, ModelAttemptResult model, List<string> restoredNow, CancellationToken cancellationToken)
    {
        if (model.Workspace is not null)
        {
            await _frozenTests.RestoreFrozenTestsAsync(plan, model.Workspace, restoredNow, cancellationToken);
        }
        else
        {
            _frozenTests.RestoreHubFrozenTests(plan, restoredNow);
        }
    }

    // The check runs in the round's workspace, and whatever its test run leaves behind is removed afterwards.
    private async Task RunRoundCheckAsync(CheckOutcome outcome, RoundCheck check, CancellationToken cancellationToken)
    {
        // The untracked files before the check: whatever the check's test run adds after it is removed (see RemoveCheckLeftoversAsync).
        IReadOnlyList<string>? leftoversBefore = await _tools.UntrackedFilesAsync(check.Plan.WorkingDirectory, cancellationToken);
        outcome.Clock.Start();
        CheckRun run = await RunCheckAsync(check, cancellationToken);
        outcome.Clock.Stop();
        await _acceptance.RemoveCheckLeftoversAsync(check.Plan, check.Step, leftoversBefore, check.Attempt, check.Tier, check.Model, check.Rung,
            check.Round, cancellationToken);
        TakeRun(outcome, run);
    }

    // A passing check goes through the whole-project check before it is synced back; a failing one gets a typecheck hint (see TypecheckAdvisor).
    private async Task JudgeRunAsync(CheckOutcome outcome, RoundCheck check, CancellationToken cancellationToken)
    {
        if (outcome.Result.Done)
        {
            outcome.FinalCheckFailure = await _acceptance.RunFinalCheckAsync(outcome.Plan, outcome.Step, check.IsFinalValidation, check.Attempt, check.Tier,
                check.Model, check.Rung, check.Round, cancellationToken);
        }
        else if (outcome.ParkReason is null)
        {
            // The check failed: type errors in the step's files may be the reason (see TypecheckAdvisor).
            outcome.TypecheckNote = await _typecheck.HintAsync(outcome.Plan, outcome.Step, check.Attempt, check.Tier, check.Model, check.Rung,
                check.Round, outcome.Result.Output ?? outcome.Result.Message, cancellationToken);
        }
    }

    private async Task<CheckRun> RunCheckAsync(RoundCheck check, CancellationToken cancellationToken)
    {
        if (check.Model.Workspace is not { } workspace)
        {
            return await RunCheckWithRepairsAsync(check, cancellationToken);
        }

        return await _machines.RunWithReconnectsAsync(
            workspace,
            token => RunCheckWithRepairsAsync(check, token),
            "running the check", cancellationToken, cancellationToken,
            new ReconnectLog(check.Plan, check.Step, check.Attempt, check.Tier),
            (exception, token) => MachineAssignment.IsWorkerCheckTransportFailureAsync(exception, workspace, token));
    }

    private void TakeRun(CheckOutcome outcome, CheckRun run)
    {
        outcome.Result = run.Result;
        outcome.CheckResult = run.Result;
        outcome.CheckNote = run.Note;
        outcome.ParkReason = run.ParkReason;
        if (!ReferenceEquals(run.Step, outcome.Step))
        {
            outcome.Step = run.Step;
            outcome.Plan = _store.Get(outcome.Plan.Id) ?? outcome.Plan;
        }
    }

    // A step whose check passed must still leave its fixed tests as they were: a refusal turns the pass into a failure.
    private async Task RefuseFrozenTestChangesAsync(CheckOutcome outcome, RoundCheck check, List<string> restoredNow, CancellationToken cancellationToken)
    {
        if (!outcome.Result.Done || _frozenTests.ImplementationSetsFor(outcome.Plan, outcome.Step) is not { Count: > 0 } frozenSets)
        {
            return;
        }

        await RestoreRoundFrozenTestsAsync(outcome.Plan, check.Model, restoredNow, cancellationToken);
        if (await _frozenTests.FrozenTestsRefusalAsync(outcome.Plan, frozenSets, cancellationToken) is { } frozenRefusal)
        {
            outcome.Result = new StepCompletion(false, frozenRefusal, frozenRefusal, outcome.Result.Restored);
        }
    }

    // The work goes back to the hub once the check has run in the workspace, and the fail-first rule looks at what that check showed.
    private async Task SyncWorkspaceAsync(CheckOutcome outcome, RoundCheck check, CancellationToken cancellationToken)
    {
        if (check.Model.Workspace is not { } workspace)
        {
            return;
        }

        await _machines.SyncCheckedWorkspaceAsync(outcome.Plan, outcome.Step, check.Attempt, check.Tier, check.Model.Machine, check.Model.ModelNode,
            workspace, cancellationToken);
        outcome.FailFirst = await CheckFailFirstAsync(outcome.Plan, outcome.Step, check.Attempt, check.Tier, check.Model, workspace,
            check.IsFinalValidation, outcome.Result, cancellationToken);
    }
}
