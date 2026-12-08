using System.Diagnostics;

namespace AgentFleet;

/// <summary>
/// Runs a step's check on what one round did: the check stages, the frozen tests, and the sync of the workspace to
/// the hub.
/// </summary>
internal sealed partial class StepChecks
{
    private readonly IPlanRunLog _store;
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

    /// <summary>
    /// Takes the runner core, the step history, the acceptance rules, the machine assignment and the check helpers.
    /// </summary>
    public StepChecks(PlanRunnerCore core, StepHistory history, StepAcceptance acceptance, MachineAssignment machines, CheckHelpers helpers)
    {
        _store = core.Store;
        _tools = core.Tools;
        _logger = core.Logger;
        _options = core.Options;
        _services = core.Services;
        _baselines = history.Baselines;
        _unverified = helpers.Unverified;
        _machines = machines;
        _acceptance = acceptance;
        _typecheck = helpers.Typecheck;
        _frozenTests = helpers.FrozenTests;
        _healer = helpers.Healer;
        _environment = helpers.Environment;
        _startingState = history.StartingState;
    }

    // What a round's check has produced so far: the attempt as the check leaves it (its plan and step change when the check is
    // repaired), and the notes and results that become the CheckedRound.
    private sealed class CheckOutcome(RepairRound round)
    {
        public StepAttemptSite Site { get; set; } = round.Site;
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
    internal async Task<CheckedRound> CheckRoundAsync(RepairRound round, List<string> restoredNow, CancellationToken cancellationToken)
    {
        StepAttemptSite site = round.Site;
        var outcome = new CheckOutcome(round);
        try
        {
            await RunCheckStagesAsync(outcome, round, restoredNow, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && site.Model.Workspace is not null)
        {
            (string failure, outcome.TimedOut) = await DescribeWorkerCheckExceptionAsync(outcome.Site, site.Model.Workspace, exception,
                cancellationToken);
            outcome.Result = new StepCompletion(false, failure, failure);
            outcome.CheckResult = outcome.Result;
        }
        catch (FrozenTestsUnrestorableException exception) when (site.Model.Workspace is null)
        {
            // A hub round whose fixed test cannot be put back fails at once: the check would otherwise judge the wrong test.
            _logger.LogWarning("Plan {PlanId} step {StepId}: {Message}", site.Plan.Id, site.Step.Id, exception.Message);
            outcome.Result = new StepCompletion(false, exception.Message, exception.Message);
        }
        finally
        {
            // A check that threw (a timed-out command, a lost connection) still has its time stopped here.
            outcome.Clock.Stop();
            site.Model.Workspace?.Dispose();
        }

        if (!outcome.Result.Done && (outcome.TimedOut || KilledAtTimeLimit(outcome.Result)))
        {
            NoteHungCheck(round, outcome.Site);
        }

        return new CheckedRound(outcome.Result, outcome.CheckResult, outcome.CheckNote, outcome.ParkReason, outcome.FailFirst,
            outcome.FinalCheckFailure, outcome.TypecheckNote, outcome.TimedOut, outcome.Clock.Elapsed.TotalSeconds, outcome.Site.Plan, outcome.Site.Step);
    }

    // The stages of one round's check, in the workspace the round ran in. The workspace scope and the telemetry span cover all of them.
    private async Task RunCheckStagesAsync(CheckOutcome outcome, RepairRound round, List<string> restoredNow, CancellationToken cancellationToken)
    {
        StepAttemptSite site = round.Site;
        using IDisposable? workerScope = site.Model.Workspace?.Enter();
        if (round.IsFinalValidation)
        {
            AnnounceFinalValidation(round);
        }

        using Activity? checkActivity = FleetTelemetry.StartPlanCheck(new PlanActivityTags(
            site.Plan.Id, site.Step.Id, site.Attempt, round.Round, round.Rung, site.Model.Machine, site.Model.ModelNode));
        await RestoreRoundFrozenTestsAsync(site.Plan, site.Model, restoredNow, cancellationToken);
        await RunRoundCheckAsync(outcome, round, cancellationToken);
        await RefuseFrozenTestChangesAsync(outcome, restoredNow, cancellationToken);
        await JudgeRunAsync(outcome, round, cancellationToken);
        await SyncWorkspaceAsync(outcome, round, cancellationToken);
    }

    private void AnnounceFinalValidation(RepairRound round)
    {
        string snapshot = round.Site.Model.Workspace?.SnapshotId() ?? "unavailable";
        _store.AddEvent(round.Scope.PlanId, round.Scope.Event(RunEventKind.FinalValidationStarted,
                $"Runner is executing the approved final check: `{round.Site.Step.Verify}` on source snapshot `{snapshot}`.")
            with { Node = RunText.ViaNode(round.Site.Model.Summary) });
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
    private async Task RunRoundCheckAsync(CheckOutcome outcome, RepairRound round, CancellationToken cancellationToken)
    {
        // The untracked files before the check: whatever the check's test run adds after it is removed (see RemoveCheckLeftoversAsync).
        IReadOnlyList<string>? leftoversBefore = await _tools.Git.UntrackedFilesAsync(outcome.Site.Plan.WorkingDirectory, cancellationToken);
        outcome.Clock.Start();
        CheckRun run = await RunCheckAsync(round, cancellationToken);
        outcome.Clock.Stop();
        StepAttemptSite site = outcome.Site;
        await _acceptance.RemoveCheckLeftoversAsync(new LadderRound(site, round.Rung, round.Round), leftoversBefore, cancellationToken);
        TakeRun(outcome, run);
    }

    // A passing check goes through the whole-project check before it is synced back; a failing one gets a typecheck hint (see TypecheckAdvisor).
    private async Task JudgeRunAsync(CheckOutcome outcome, RepairRound round, CancellationToken cancellationToken)
    {
        StepAttemptSite site = outcome.Site;
        if (outcome.Result.Done)
        {
            outcome.FinalCheckFailure = await _acceptance.RunFinalCheckAsync(
                new FinalCheckInput(new LadderRound(site, round.Rung, round.Round), round.IsFinalValidation), cancellationToken);
        }
        else if (outcome.ParkReason is null)
        {
            // The check failed: type errors in the step's files may be the reason (see TypecheckAdvisor).
            outcome.TypecheckNote = await _typecheck.HintAsync(round with { Site = site }, outcome.Result.Output ?? outcome.Result.Message,
                cancellationToken);
        }
    }

    private async Task<CheckRun> RunCheckAsync(RepairRound round, CancellationToken cancellationToken)
    {
        if (round.Site.Model.Workspace is not { } workspace)
        {
            return await RunCheckWithRepairsAsync(round, cancellationToken);
        }

        return await _machines.RunWithReconnectsAsync(
            workspace,
            token => RunCheckWithRepairsAsync(round, token),
            new ReconnectCall("running the check", cancellationToken, cancellationToken,
                new ReconnectLog(round.Site.Plan, round.Site.Step, round.Site.Attempt, round.Site.Tier),
                (exception, token) => MachineAssignment.IsWorkerCheckTransportFailureAsync(exception, workspace, token)));
    }

    private void TakeRun(CheckOutcome outcome, CheckRun run)
    {
        outcome.Result = run.Result;
        outcome.CheckResult = run.Result;
        outcome.CheckNote = run.Note;
        outcome.ParkReason = run.ParkReason;
        if (!ReferenceEquals(run.Step, outcome.Site.Step))
        {
            outcome.Site = outcome.Site with { Step = run.Step, Plan = _store.Get(outcome.Site.Plan.Id) ?? outcome.Site.Plan };
        }
    }

    // A step whose check passed must still leave its fixed tests as they were: a refusal turns the pass into a failure.
    private async Task RefuseFrozenTestChangesAsync(CheckOutcome outcome, List<string> restoredNow, CancellationToken cancellationToken)
    {
        if (!outcome.Result.Done || _frozenTests.ImplementationSetsFor(outcome.Site.Plan, outcome.Site.Step) is not { Count: > 0 } frozenSets)
        {
            return;
        }

        await RestoreRoundFrozenTestsAsync(outcome.Site.Plan, outcome.Site.Model, restoredNow, cancellationToken);
        if (await _frozenTests.FrozenTestsRefusalAsync(outcome.Site.Plan, frozenSets, cancellationToken) is { } frozenRefusal)
        {
            outcome.Result = new StepCompletion(false, frozenRefusal, frozenRefusal, outcome.Result.Restored);
        }
    }

    // The work goes back to the hub once the check has run in the workspace, and the fail-first rule looks at what that check showed.
    private async Task SyncWorkspaceAsync(CheckOutcome outcome, RepairRound round, CancellationToken cancellationToken)
    {
        if (outcome.Site.Model.Workspace is not { } workspace)
        {
            return;
        }

        await _machines.SyncCheckedWorkspaceAsync(outcome.Site, workspace, cancellationToken);
        outcome.FailFirst = await CheckFailFirstAsync(outcome.Site, workspace, round.IsFinalValidation, outcome.Result, cancellationToken);
    }
}
