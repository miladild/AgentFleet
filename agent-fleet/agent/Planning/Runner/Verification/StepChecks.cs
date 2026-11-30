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

    /// <summary>
    /// Runs the step's check on what a round did, in the workspace the round ran in, and gives that workspace up: the
    /// frozen tests are put back first, the work is synced to the hub afterwards, and a check that throws is a failure.
    /// </summary>
    internal async Task<CheckedRound> CheckRoundAsync(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model,
        int rung, int round, bool isFinalValidation, List<string> restoredNow, CancellationToken cancellationToken)
    {
        StepCompletion result;
        string? checkNote = null;
        string? parkReason = null;
        FailFirstResult? failFirst = null;
        StepAcceptance.FinalCheckFailure? finalCheckFailure = null;
        string? typecheckNote = null;
        // How long the check ran, and whether the runner's time limit ended it: the check's run-log event records both.
        var checkClock = new Stopwatch();
        bool checkTimedOut = false;
        // The check's own result, before any rule below turns a passing check into a step sent back.
        StepCompletion? checkResult = null;
        try
        {
            using IDisposable? workerScope = model.Workspace?.Enter();
            if (isFinalValidation)
            {
                string snapshot = model.Workspace?.SnapshotId() ?? "unavailable";
                StepEventScope finalAt = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
                _store.AddEvent(finalAt.PlanId, finalAt.Event(RunEventKind.FinalValidationStarted,
                        $"Runner is executing the approved final check: `{step.Verify}` on source snapshot `{snapshot}`.")
                    with { Node = RunText.ViaNode(model.Summary) });
            }

            // A check that cannot run or finish, or a machine without the project's own dependencies, is repaired here and
            // the check runs again in the same workspace, so it costs no round.
            using Activity? checkActivity = FleetTelemetry.StartPlanCheck(plan.Id, step.Id, attempt, round, rung,
                model.Machine, model.ModelNode);
            if (model.Workspace is not null) await _frozenTests.RestoreFrozenTestsAsync(plan, model.Workspace, restoredNow, cancellationToken);
            else _frozenTests.RestoreHubFrozenTests(plan, restoredNow);
            // The untracked files before the check: whatever the check's test run adds after it is removed (see RemoveCheckLeftoversAsync).
            IReadOnlyList<string>? leftoversBefore = await _tools.UntrackedFilesAsync(plan.WorkingDirectory, cancellationToken);
            checkClock.Start();
            CheckRun run = model.Workspace is null
                ? await RunCheckWithRepairsAsync(plan, step, attempt, tier, rung, round, model, cancellationToken)
                : await _machines.RunWithReconnectsAsync(
                    model.Workspace,
                    token => RunCheckWithRepairsAsync(plan, step, attempt, tier, rung, round, model, token),
                    "running the check", cancellationToken, cancellationToken,
                    plan, step, attempt, tier,
                    (exception, token) => MachineAssignment.IsWorkerCheckTransportFailureAsync(exception, model.Workspace, token));
            checkClock.Stop();
            await _acceptance.RemoveCheckLeftoversAsync(plan, step, leftoversBefore, attempt, tier, model, rung, round, cancellationToken);
            result = run.Result;
            checkResult = result;
            checkNote = run.Note;
            parkReason = run.ParkReason;
            if (!ReferenceEquals(run.Step, step))
            {
                step = run.Step;
                plan = _store.Get(plan.Id) ?? plan;
            }

            if (result.Done && _frozenTests.ImplementationSetsFor(plan, step) is { Count: > 0 } frozenSets)
            {
                if (model.Workspace is not null) await _frozenTests.RestoreFrozenTestsAsync(plan, model.Workspace, restoredNow, cancellationToken);
                else _frozenTests.RestoreHubFrozenTests(plan, restoredNow);
                if (await _frozenTests.FrozenTestsRefusalAsync(plan, frozenSets, cancellationToken) is { } frozenRefusal)
                    result = new StepCompletion(false, frozenRefusal, frozenRefusal, result.Restored);
            }

            // The plan's whole-project check runs on this step's changes before they are synced back (see StepAcceptance.FinalCheck).
            if (result.Done)
            {
                finalCheckFailure = await _acceptance.RunFinalCheckAsync(plan, step, isFinalValidation, attempt, tier, model, rung, round, cancellationToken);
            }
            else if (parkReason is null)
            {
                // The check failed: type errors in the step's files may be the reason (see TypecheckAdvisor).
                typecheckNote = await _typecheck.HintAsync(plan, step, attempt, tier, model, rung, round, result.Output ?? result.Message, cancellationToken);
            }

            if (model.Workspace is not null)
            {
                await _machines.SyncCheckedWorkspaceAsync(plan, step, attempt, tier, model.Machine, model.ModelNode, model.Workspace, cancellationToken);

                failFirst = await CheckFailFirstAsync(plan, step, attempt, tier, model, model.Workspace, isFinalValidation, result, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException && model.Workspace is not null)
        {
            (string failure, checkTimedOut) = await DescribeWorkerCheckExceptionAsync(plan, step, attempt, tier, model, model.Workspace, exception,
                cancellationToken);
            result = new StepCompletion(false, failure, failure);
            checkResult = result;
        }
        catch (FrozenTestsUnrestorableException exception) when (model.Workspace is null)
        {
            // A hub round whose fixed test cannot be put back fails at once: the check would otherwise judge the wrong test.
            _logger.LogWarning("Plan {PlanId} step {StepId}: {Message}", plan.Id, step.Id, exception.Message);
            result = new StepCompletion(false, exception.Message, exception.Message);
        }
        finally
        {
            // A check that threw (a timed-out command, a lost connection) still has its time stopped here.
            checkClock.Stop();
            model.Workspace?.Dispose();
        }

        return new CheckedRound(result, checkResult, checkNote, parkReason, failFirst, finalCheckFailure, typecheckNote, checkTimedOut,
            checkClock.Elapsed.TotalSeconds, plan, step);
    }
}
