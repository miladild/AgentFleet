using System.Diagnostics;

namespace AgentFleet;

// One step from its first attempt to done, parked or blocked.
internal sealed partial class PlanRunner
{
    /// <summary>
    /// One step, as rounds in a conversation: the model works, the runner runs the approved check, and a failure goes back
    /// into the same conversation (a round) instead of starting a new one. Rounds stop paying off when a round changes
    /// nothing, the same failures come back with no file changed, or a rung's round budget is used: the step then climbs
    /// the repair ladder (see <see cref="RepairLadder"/>). An attempt is one conversation with a model; machine outages and
    /// other failures that give no verdict wait or reroute without using a round or an attempt.
    /// </summary>
    private async Task<bool> RunStepAsync(
        PlanRecord plan,
        PlanStep step,
        CancellationToken cancellationToken,
        int firstAttempt = 1,
        string? previousFailure = null,
        bool deferPlanBlock = false,
        string? initialModelOverride = null,
        string? initialWorkspaceOverride = null,
        IStepSession? continuingSession = null)
    {
        string? lastFailure = previousFailure;
        string? workspaceOverride = initialWorkspaceOverride;
        string? modelOverride = initialModelOverride;
        PlanRunEvent[] earlierEvents = StepEventsSinceRetry(plan.Id, step.Id);
        int waits = earlierEvents.Count(runEvent => runEvent.Kind == RunEventKind.Waiting);

        // Machines that failed since the step last waited or got an answer. A failed call may move to another machine at
        // once, but never to one that failed a moment ago: with the worker and the hub both down that would bounce between
        // them as fast as the refusals come back, instead of waiting.
        var failedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failedWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RepairPosition position = RepairLadder.PositionFrom(earlierEvents);
        int rung = position.Rung;
        int roundsInRung = position.RoundsInRung;
        int roundsTotal = position.RoundsTotal;
        int? bestFailing = RepairLadder.BestFailing(earlierEvents);
        // Rounds in a row whose check failed only on tests the step wrote itself (see RuleOnOwnTestAsync).
        int ownTestRounds = 0;
        // A ruling is given once per step, so its note leads every later failure of the step, not only the next one: measured, a
        // ruler named the exact fix, the next answer made no tool call, and the seven rounds after it never saw the ruling again.
        // A code-wrong ruling from before the runner's own retry of this step is kept (see CarriedRulingOf), for as long as the check
        // fails with the error it was made for (see RulingFailure).
        CarriedRuling? carriedRuling = CarriedRulingOf(plan.Id, step.Id);
        string? rulingNote = carriedRuling?.Note;
        string? rulingLine = carriedRuling?.FailureLine;
        if (rulingNote is not null && !string.IsNullOrWhiteSpace(lastFailure)) lastFailure = $"{rulingNote}\n\n{lastFailure}";
        TimeSpan worked = TimeSpan.FromSeconds(earlierEvents
            .Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).Sum(runEvent => runEvent.DurationSeconds ?? 0));
        string? hub = _fleetOptions?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;
        bool hubAllowed = hub is not null && HubRescueAllowed(plan, step);

        // A restart loses the open conversation, but not the rung: a step that had climbed to the hub stays on it.
        if (modelOverride is null && rung >= RepairLadder.HubRung && hubAllowed)
        {
            modelOverride = hub;
        }

        IStepSession? session = continuingSession;
        IStepSession? rewriteSession = null;
        bool verifyOnly = false;
        string? conversationWorkspace = null;
        RoundOutcome? lastRound = null;
        string? lastCheckOutput = null;
        string? lastUnverified = null;
        bool lastReviewFailed = false;
        string? handover = null;
        bool gaveUp = false;
        StepCheckpoint? best = null;
        RollbackNote? rollback = null;

        // The restart landed after the last round of a rung and before the climb was written down.
        int restartRounds = RoundsAllowed(Rewrites(plan, step, rung, modelOverride ?? workspaceOverride ?? step.Machine));
        if (roundsInRung >= restartRounds)
        {
            RepairDecision spent = RepairLadder.Decide(rung, roundsInRung, restartRounds, noChange: false, string.Empty, hubRungAvailable: false);
            if (spent.Move == RepairMove.GiveUp)
            {
                gaveUp = true;
            }
            else
            {
                modelOverride = await ClimbAsync(plan, step, spent, rung, firstAttempt, step.Tier, modelOverride, workspaceOverride, null, hub, hubAllowed, cancellationToken);
                rung = spent.ToRung;
                roundsInRung = 0;
            }
        }

        for (int attempt = firstAttempt; attempt <= MaxAttemptsPerStep && !gaveUp; attempt++)
        {
            session ??= IsTestsStep(step) ? _agent.OpenSession(PlanRunnerToolPolicy.TestWriterRole) : _agent.OpenSession();
            IStepSession conversation = session;
            if (!conversation.HasHistory)
            {
                conversationWorkspace = null;
            }

            bool conversationOver = false;
            // Rounds of this attempt whose check hit an infrastructure outcome and were not charged to the rung (see StuckGuardEnabled).
            int unchargedRounds = 0;
            while (!conversationOver)
            {
                if (plan.RunDeadlineUtc is { } deadline && _utcNow() >= deadline)
                {
                    BlockForDeadline(plan, step, attempt, deferPlanBlock);
                    return false;
                }

                if (worked >= _stepClock)
                {
                    ParkForStepClock(plan, step, attempt, worked, best);
                    return false;
                }

                string tier = step.Tier;
                int round = roundsInRung + 1;
                string? repairMessage = null;
                string? brief = null;
                bool briefHasPacket = false;
                // The machine that will answer, as far as it is known yet: what is sent to it is sized to its window.
                string? answering = modelOverride ?? workspaceOverride ?? conversationWorkspace ?? step.Machine;
                // A stuck step on small files starts afresh by asking for the files whole, one conversation for each round.
                bool rewrite = lastFailure is not null && Rewrites(plan, step, rung, answering);
                // A conversation asked for whole files has no tools, so any other round after it starts a new one.
                if (!rewrite && rewriteSession is not null && ReferenceEquals(conversation, rewriteSession))
                {
                    session = IsTestsStep(step) ? _agent.OpenSession(PlanRunnerToolPolicy.TestWriterRole) : _agent.OpenSession();
                    conversation = session;
                    conversationWorkspace = null;
                }

                if (rewrite)
                {
                    session = rewriteSession = _agent.OpenSession(PlanRunnerToolPolicy.FileRewriteRole);
                    conversation = session;
                    conversationWorkspace = null;
                    repairMessage = RewriteMessage(plan, step, lastFailure!);
                }
                else if (conversation.HasHistory)
                {
                    repairMessage = BuildRepairMessage(plan, step, lastFailure, round, lastRound, handover, rollback, answering);
                    if (IsTestsStep(step)) repairMessage = PlanTestsStepPrompt.Append(repairMessage, plan.Requirements);
                }
                else if (RepairMessages.Brief(StepEventsSinceRetry(plan.Id, step.Id),
                             SmallWindow(ContextWindowOf(answering, step.Tier)) ? RepairMessages.SmallWindowRounds : RepairMessages.BriefRounds)
                         is { Length: > 0 } earlierRounds)
                {
                    string? packet = ContextPacketFor(plan, step, lastFailure, rollback, answering, fresh: true);
                    briefHasPacket = packet is not null;
                    brief = packet is null ? earlierRounds : packet + "\n" + earlierRounds;
                }

                handover = null;
                bool continuing = repairMessage is not null;
                DateTimeOffset roundStarted = _utcNow();
                using Activity? roundActivity = FleetTelemetry.StartPlanRound(plan.Id, step.Id, attempt, round, rung,
                    workspaceOverride ?? conversationWorkspace ?? step.Machine, modelOverride);
                ModelAttemptResult model = await RunModelAttemptAsync(
                    plan, step, attempt, lastFailure, tier, parallelGroup: false, cancellationToken: cancellationToken,
                    workspaceOverride: workspaceOverride ?? (continuing ? conversationWorkspace : null), modelMachineOverride: modelOverride,
                    round: new RoundContext(conversation, rung, round, repairMessage, brief, briefHasPacket, rewrite, verifyOnly),
                    limit: LimitFor(plan, worked));
                roundActivity?.SetTag("fleet.model_node", model.ModelNode);
                roundActivity?.SetTag("fleet.workspace_node", model.Machine);
                if (_testFirstMode == TestFirstMode.On && !IsTestsStep(step) && model.Dispute is { } dispute)
                    RecordDispute(plan, step, attempt, tier, model, rung, round, dispute);
                if ((!IsTestsStep(step) || _testFirstSnapshotAttempts.TryAdd($"{plan.Id}:{step.Id}", true)) && model.WorkBefore is { } firstSnapshot)
                    _failFirstSnapshots.TryAdd($"{plan.Id}:{step.Id}", firstSnapshot);
                if (model.Machine is not null)
                {
                    conversationWorkspace = model.Machine;
                }

                if (!model.ShouldVerify)
                {
                    model.Workspace?.Dispose();
                    WorkChange failedAttemptChange = await ChangedFilesSinceAsync(plan, model.WorkBefore, cancellationToken);
                    RoundOutcome failedRound = await RecordRoundClassifiedAsync(plan, step, attempt, model, model.Failure ?? string.Empty,
                        passed: false, failedAttemptChange.Files, rung);
                    FailureClass roundClass = failedRound.Class;
                    if (model.WorkspaceFailure is { } workspaceFailure)
                    {
                        if (model.ReroutableWorkspaceFailure)
                        {
                            failedWorkspaces.Add(model.Machine ?? string.Empty);
                            (string? alternate, string detail) = await SelectRetryMachineAsync(plan, step, tier, cancellationToken);
                            if (alternate is not null && failedWorkspaces.Contains(alternate))
                            {
                                detail = $"{alternate} failed a moment ago too, so Fleet waits instead of moving between machines that are both down.";
                                alternate = null;
                            }

                            if (alternate is not null)
                            {
                                workspaceOverride = alternate;
                                if (step.Machine is not null)
                                {
                                    // A user-selected worker failed before the model could edit anything. Persist the
                                    // safe same-tier replacement so a later restart keeps using it.
                                    step = step with { Machine = alternate };
                                    _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id,
                                        currentStep => currentStep with { Machine = alternate }));
                                    plan = _store.Get(plan.Id)!;
                                }
                                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RecoveryRouted, tier,
                                    node: null,
                                    detail: $"Worker staging failed before model tools or edits. {detail}",
                                    modelNode: null, workspaceNode: alternate, rung: rung, round: round);
                                continue;
                            }

                            GiveBackAttempt(plan.Id, step.Id, attempt, conversation);
                            int waitNumber = ++waits;
                            TimeSpan delay = _transientDelay(waitNumber - 1);
                            delay = DelayWithinRunDeadline(plan, delay);
                            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.Waiting, tier, node: model.Machine,
                                detail: $"Worker staging failed before model tools or edits ({Summarize(workspaceFailure)}). {detail} Waiting {Duration(delay)} (wait {waitNumber}) before retrying; this does not count as a model attempt.",
                                modelNode: null, workspaceNode: model.Machine, rung: rung, round: round);
                            await DelayBeforeRetryAsync(delay, cancellationToken);
                            failedWorkspaces.Clear();
                            continue;
                        }

                        ParkForEnvironment(plan, step, attempt, tier, model.Machine, workspaceFailure,
                            "the selected worker workspace is not configured or could not be staged");
                        return false;
                    }

                    if (roundClass == FailureClass.Environment)
                    {
                        ParkForEnvironment(plan, step, attempt, tier, model.ModelNode, model.Failure ?? "The model route failed with an environment error.",
                            "the selected model machine has a permission, security, or runtime problem");
                        return false;
                    }

                    if (roundClass is FailureClass.Infra or FailureClass.Unknown)
                    {
                        // The next message is about the check's output; a failed call only gives the failure to speak of
                        // when there is nothing better, as for a first message that never reached a model.
                        if (!conversation.HasHistory && string.IsNullOrWhiteSpace(lastFailure))
                        {
                            lastFailure = model.Failure;
                        }

                        int unknownFailures = CountClassifiedRounds(plan.Id, step.Id, FailureClass.Unknown);
                        if (roundClass == FailureClass.Unknown && unknownFailures >= 5)
                        {
                            ParkForUnknown(plan, step, attempt, model.FailureException, model.Failure);
                            return false;
                        }

                        if (roundClass == FailureClass.Infra)
                        {
                            failedModels.Add(model.ModelNode ?? string.Empty);
                            string? route = IsWorkerTransportFailure(model.FailureException)
                                ? null
                                : await RouteFailedModelAsync(plan, step, tier, model.ModelNode, model.Machine,
                                    attempt, cancellationToken, recentlyFailed: failedModels);
                            if (route is not null)
                            {
                                modelOverride = route;
                                continue;
                            }
                        }

                        GiveBackAttempt(plan.Id, step.Id, attempt, conversation);
                        if (roundClass == FailureClass.Unknown)
                        {
                            TimeSpan delay = DelayWithinRunDeadline(plan, TimeSpan.FromSeconds(20 * unknownFailures));
                            string failedNode = model.ModelNode ?? "the selected model machine";
                            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.Waiting, tier, node: model.ModelNode,
                                detail: $"Unknown failure on {failedNode}: {Summarize(model.Failure ?? "unknown failure")}. Waiting at least {Duration(delay)} (unknown failure {unknownFailures} of 5) before retrying; this does not count as an attempt.",
                                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                            await DelayBeforeRetryAsync(delay, cancellationToken);
                            failedModels.Clear();
                            continue;
                        }

                        failedModels.Clear();
                        (modelOverride, waits) = await WaitForInfrastructureRecoveryAsync(plan, step, tier,
                            model.ModelNode, model.Machine, attempt, model.Failure, waits, cancellationToken,
                            allowRoute: !IsWorkerTransportFailure(model.FailureException));
                        continue;
                    }

                    // A failure that is neither a machine nor an environment problem and gave no verdict: it costs a round.
                    if (!conversation.HasHistory && string.IsNullOrWhiteSpace(lastFailure))
                    {
                        lastFailure = model.Failure;
                    }

                    roundsInRung++;
                    roundsTotal++;
                    RepairDecision failedDecision = RepairLadder.Decide(rung, roundsInRung, RoundsAllowed(rewrite), noChange: false, string.Empty,
                        HubRungAvailable(step, hub, hubAllowed, model.ModelNode));
                    if (failedDecision.Move != RepairMove.NextRound)
                    {
                        (rung, roundsInRung, modelOverride, conversationOver, gaveUp, handover) = await MoveAsync(
                            plan, step, failedDecision, rung, attempt, tier, model, modelOverride, workspaceOverride, hub, hubAllowed, cancellationToken);
                        if (conversationOver) session = null;
                    }

                    continue;
                }

                failedModels.Clear();
                failedWorkspaces.Clear();
                StepCompletion result;
                string? checkNote = null;
                string? parkReason = null;
                FailFirstResult? failFirst = null;
                FinalCheckFailure? finalCheckFailure = null;
                string? typecheckNote = null;
                List<string> restoredNow = [];
                List<string> frozenNow = [];
                bool isFinalValidation = !IsTestsStep(step) && step.Id == plan.Steps.Max(candidate => candidate.Id);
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
                        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FinalValidationStarted, tier,
                            node: ViaNode(model.Summary), detail: $"Runner is executing the approved final check: `{step.Verify}` on source snapshot `{snapshot}`.",
                            modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                    }

                    // A check that cannot run or finish, or a machine without the project's own dependencies, is repaired here and
                    // the check runs again in the same workspace, so it costs no round.
                    using Activity? checkActivity = FleetTelemetry.StartPlanCheck(plan.Id, step.Id, attempt, round, rung,
                        model.Machine, model.ModelNode);
                    if (model.Workspace is not null) await RestoreFrozenTestsAsync(plan, model.Workspace, restoredNow, cancellationToken);
                    else RestoreHubFrozenTests(plan, restoredNow);
                    // The untracked files before the check: whatever the check's test run adds after it is removed (see RemoveCheckLeftoversAsync).
                    IReadOnlyList<string>? leftoversBefore = await _tools.UntrackedFilesAsync(plan.WorkingDirectory, cancellationToken);
                    checkClock.Start();
                    CheckRun run = model.Workspace is null
                        ? await RunCheckWithRepairsAsync(plan, step, attempt, tier, rung, round, model, cancellationToken)
                        : await RunWithReconnectsAsync(
                            model.Workspace,
                            token => RunCheckWithRepairsAsync(plan, step, attempt, tier, rung, round, model, token),
                            "running the check", cancellationToken, cancellationToken,
                            plan, step, attempt, tier,
                            (exception, token) => IsWorkerCheckTransportFailureAsync(exception, model.Workspace, token));
                    checkClock.Stop();
                    await RemoveCheckLeftoversAsync(plan, step, leftoversBefore, attempt, tier, model, rung, round, cancellationToken);
                    result = run.Result;
                    checkResult = result;
                    checkNote = run.Note;
                    parkReason = run.ParkReason;
                    if (!ReferenceEquals(run.Step, step))
                    {
                        step = run.Step;
                        plan = _store.Get(plan.Id) ?? plan;
                    }

                    if (result.Done && ImplementationSetsFor(plan, step) is { Count: > 0 } frozenSets)
                    {
                        if (model.Workspace is not null) await RestoreFrozenTestsAsync(plan, model.Workspace, restoredNow, cancellationToken);
                        else RestoreHubFrozenTests(plan, restoredNow);
                        if (await FrozenTestsRefusalAsync(plan, frozenSets, cancellationToken) is { } frozenRefusal)
                            result = new StepCompletion(false, frozenRefusal, frozenRefusal, result.Restored);
                    }

                    // The plan's whole-project check runs on this step's changes before they are synced back (see PlanRunnerRegression).
                    if (result.Done)
                    {
                        finalCheckFailure = await RunFinalCheckAsync(plan, step, isFinalValidation, attempt, tier, model, rung, round, cancellationToken);
                    }
                    else if (parkReason is null)
                    {
                        // The check failed: type errors in the step's files may be the reason (see PlanRunnerTypecheck).
                        typecheckNote = await TypecheckHintAsync(plan, step, attempt, tier, model, rung, round, result.Output ?? result.Message, cancellationToken);
                    }

                    if (model.Workspace is not null)
                    {
                        await SyncCheckedWorkspaceAsync(plan, step, attempt, tier, model, model.Workspace, cancellationToken);

                        if (!IsTestsStep(step) && result.Done && !(isFinalValidation && plan.Steps.Count > 1) && _failFirstMode != FailFirstMode.Off &&
                            _failFirstSnapshots.TryGetValue($"{plan.Id}:{step.Id}", out PlanTools.WorkSnapshot? stepStart))
                        {
                            WorkChange current = await ChangedFilesSinceAsync(plan, stepStart, cancellationToken);
                            string[] tests = current.Files.Where(IsTestPath).ToArray();
                            string[] code = current.Files.Where(path => !IsTestPath(path)).ToArray();
                            if (tests.Length == 0)
                                failFirst = new FailFirstResult("no-test-changes", [] , null);
                            else if (code.Length == 0)
                                failFirst = new FailFirstResult("tests-only", tests, null);
                            else if (UnverifiedPassReason(plan, step, model, current.Files, isFinalValidation, result.Output ?? result.Message) is null)
                            {
                                IReadOnlyDictionary<string, byte[]?>? overlay = FailFirst.CreateOverlay(stepStart, current.Files, plan.WorkingDirectory!,
                                    (head, relative) => FailFirst.ReadHead(plan.WorkingDirectory!, head, relative));
                                if (overlay is null)
                                    failFirst = new FailFirstResult("unavailable", tests, null);
                                else
                                {
                                    try
                                    {
                                        FailFirstCheckResult scratch = await _workerWorkspaces!.RunScratchCheckAsync(plan, step, model.Machine!, model.Workspace,
                                            overlay, step.Verify ?? string.Empty, cancellationToken);
                                        string output = scratch.Output;
                                        string failOutcome = scratch.TimedOut ? "timed-out" : EnvironmentBlockReason(output) is not null ? "unavailable" : scratch.ExitCode == 0 ? "passed-before" : "failed-before";
                                        failFirst = new FailFirstResult(failOutcome, tests, scratch.ExitCode, scratch.DurationSeconds);
                                    }
                                    catch (WorkerCommandTimeoutException)
                                    {
                                        failFirst = new FailFirstResult("timed-out", tests, null);
                                    }
                                    catch (Exception exception) when (exception is not OperationCanceledException)
                                    {
                                        failFirst = new FailFirstResult("unavailable", tests, null);
                                    }
                                }
                            }
                            if (failFirst is not null)
                                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FailFirst, tier, model.Machine,
                                    FailFirst.Evidence(failFirst), modelNode: model.ModelNode, workspaceNode: model.Machine,
                                    durationSeconds: (int)Math.Ceiling(failFirst.DurationSeconds));
                        }
                        else if (!IsTestsStep(step) && result.Done && !(isFinalValidation && plan.Steps.Count > 1) && _failFirstMode != FailFirstMode.Off)
                        {
                            failFirst = new FailFirstResult("unavailable", [], null);
                            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FailFirst, tier, model.Machine,
                                FailFirst.Evidence(failFirst), modelNode: model.ModelNode, workspaceNode: model.Machine);
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException && model.Workspace is not null)
                {
                    _logger.LogError(exception, "Worker verification or sync failed for plan {PlanId} step {StepId} on {Machine}.", plan.Id, step.Id, model.Machine);
                    IWorkerWorkspaceSession workspace = model.Workspace;
                    bool commandTimedOut = false;
                    string? partialOutput = null;
                    for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
                    {
                        if (cause is WorkerCommandTimeoutException timedOut)
                        {
                            commandTimedOut = true;
                            partialOutput = timedOut.PartialOutput;
                            break;
                        }
                    }

                    string failure;
                    if (commandTimedOut && await workspace.AnswersAsync(cancellationToken))
                    {
                        checkTimedOut = true;
                        string? rerun = await RerunKilledTestRunAsync(plan, step, workspace, partialOutput, cancellationToken);
                        failure = TimedOutCheckFailure(workspace.CommandTimeout, partialOutput, plan.WorkingDirectory, rerun);
                        // The killed run, and its rerun, may have written files into the worker project. The throw above skipped the
                        // sync that follows a check in the try block, so the files are synced here, as after any other check.
                        try
                        {
                            await SyncCheckedWorkspaceAsync(plan, step, attempt, tier, model, workspace, cancellationToken);
                        }
                        catch (Exception syncException) when (syncException is not OperationCanceledException)
                        {
                            _logger.LogError(syncException,
                                "Plan {PlanId} step {StepId}: the worker project could not be synced to the hub after a killed check on {Machine}.",
                                plan.Id, step.Id, model.Machine);
                            failure = $"Worker workspace unavailable: verification or sync failed on {model.Machine}: {syncException.Message}";
                        }
                    }
                    else
                    {
                        failure = $"Worker workspace unavailable: verification or sync failed on {model.Machine}: {exception.Message}";
                    }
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

                if (parkReason is not null)
                {
                    ParkForCheck(plan, step, parkReason);
                    return false;
                }

                WorkChange change = await ChangedFilesSinceAsync(plan, model.WorkBefore, cancellationToken);
                if (IsTestsStep(step))
                {
                    _failFirstSnapshots.TryGetValue($"{plan.Id}:{step.Id}", out PlanTools.WorkSnapshot? start);
                    WorkChange total = await ChangedFilesSinceAsync(plan, start, cancellationToken);
                    bool known = start is not null && total.After is not null && start.Uncaptured.Count == 0 &&
                        total.After.Uncaptured.Count == 0 && start.Head == total.After.Head;
                    IReadOnlyList<string>? accepted = known ? total.Files : null;
                    result = DecideTestsStep(plan, step, attempt, tier, rung, round, model, result, accepted);
                    if (result.Done && accepted is not null) FreezeAcceptedTests(plan, step, accepted, frozenNow);
                }
                // A check that passes although the step changed nothing it names cannot show that the step's work is done.
                lastUnverified = !IsTestsStep(step) && result.Done ? UnverifiedPassReason(plan, step, model, change.Files, isFinalValidation, result.Output ?? result.Message) : null;
                if (lastUnverified is not null)
                {
                    string unverified = UnverifiedPassMessage(step, lastUnverified);
                    result = new StepCompletion(false, unverified, unverified, result.Restored);
                }

                if (result.Done && lastUnverified is null && _failFirstMode == FailFirstMode.Enforce && failFirst?.Outcome == "passed-before")
                {
                    const string feedback = "Your tests also pass on the code as it was before this step, so they do not test your change. Add tests for what this step must make true; they must fail without your change.";
                    result = new StepCompletion(false, feedback, feedback, result.Restored);
                }

                // A passing check does not finish a step that left a file it lists as it was: the worker gets one more round in this
                // conversation, once per attempt. If a listed file is still untouched after that round, the step is sent back too,
                // unless the round's report_blocker names the file (see UntouchedListedFilesAsync). It comes before the review, so a
                // step sent back for it is not reviewed first.
                // A step one of these rules sends back for its first (extra) round is not charged to the rung: the rounds the ladder counts
                // are for a check that fails, and a worker that passed its check should not lose a repair round to a rule's one message.
                bool checkPassed = result.Done;
                bool chargedSendBack = false;
                IReadOnlyList<string> untouched = result.Done
                    ? await UntouchedListedFilesAsync(plan, step, isFinalValidation, cancellationToken)
                    : [];
                // A worker told this many times that keeps passing its check is not sent round the ladder again: the step is taken
                // and the files it left are named, so a file that needed no change does not cost the whole ladder.
                if (untouched.Count > 0 && UntouchedSendBacksGiven(plan, step) >= _harness.UntouchedSendBacks &&
                    NotNamedByBlocker(untouched, model.Blocker) is { Count: > 0 } leftAlone)
                {
                    _store.AddEvent(plan.Id, step.Id, attempt, UntouchedAcceptedKind, tier, node: model.ModelNode ?? model.Machine,
                        detail: $"The check passed again and these listed files are still unchanged after {_harness.UntouchedSendBacks} send-backs: {string.Join(", ", leftAlone)}. The step is accepted with them named.",
                        modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                    result = result with { Restored = JoinNotes(result.Restored ?? string.Empty, $"Listed files left unchanged: {string.Join(", ", leftAlone)}.") };
                }
                else if (untouched.Count > 0 && !UntouchedRoundGiven(plan, step, attempt))
                {
                    string note = UntouchedFilesMessage(untouched);
                    _store.AddEvent(plan.Id, step.Id, attempt, UntouchedRoundKind, tier, node: model.ModelNode ?? model.Machine,
                        detail: $"The check passed, but these listed files were not changed: {string.Join(", ", untouched)}. The worker gets one more round before the step is accepted.",
                        modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                    result = new StepCompletion(false, note, note, result.Restored);
                }
                else if (untouched.Count > 0 && NotNamedByBlocker(untouched, model.Blocker) is { Count: > 0 } stillUntouched)
                {
                    string note = StillUntouchedMessage(stillUntouched);
                    _store.AddEvent(plan.Id, step.Id, attempt, UntouchedSentBackKind, tier, node: model.ModelNode ?? model.Machine,
                        detail: $"Still unchanged after the extra round: {string.Join(", ", stillUntouched)}. The step is sent back.",
                        modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                    chargedSendBack = true;
                    result = new StepCompletion(false, note, note, result.Restored);
                }

                // Files the step left behind that the plan does not name get one extra round too, once per attempt (see
                // UnlistedNewFiles). A step the untouched rule just sent back is not given a second message in the same round.
                IReadOnlyList<string> unlisted = result.Done && !UnlistedRoundGiven(plan, step, attempt)
                    ? UnlistedNewFiles(plan, step, isFinalValidation)
                    : [];
                if (unlisted.Count > 0)
                {
                    string note = UnlistedFilesMessage(unlisted);
                    _store.AddEvent(plan.Id, step.Id, attempt, UnlistedRoundKind, tier, node: model.ModelNode ?? model.Machine,
                        detail: $"The check passed, but these files were created and are not part of this step: {UnlistedNames(unlisted)}. The worker gets one more round before the step is accepted.",
                        modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round, changedFiles: unlisted);
                    result = new StepCompletion(false, note, note, result.Restored);
                }

                // A passing step whose whole-project check failed gets one round too, once per attempt (see PlanRunnerRegression).
                // It comes before the review, so a step sent back for it is not reviewed first.
                if (finalCheckFailure is not null)
                {
                    result = WithFinalCheckRound(plan, step, attempt, tier, model, rung, round, result, finalCheckFailure);
                }

                // Debugging output the step left in its changed files gets one more round too, once per attempt (see DebugOutputLines).
                // It comes after the rules above, so a step any of them sent back is looked at on its next passing check. Lines
                // still there after that round are named in the step-done note, which reads the completion's note.
                IReadOnlyList<DebugLine> debugLines = result.Done ? await DebugOutputLinesAsync(plan, step, attempt, change.Files, cancellationToken) : [];
                if (debugLines.Count > 0 && !DebugRoundGiven(plan, step, attempt))
                {
                    string note = DebugOutputMessage(debugLines);
                    _store.AddEvent(plan.Id, step.Id, attempt, DebugOutputRoundKind, tier, node: model.ModelNode ?? model.Machine,
                        detail: $"The check passed, but these lines print debugging output: {DebugLocations(debugLines)}. The worker gets one more round before the step is accepted.",
                        modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                    result = new StepCompletion(false, note, note, result.Restored);
                }
                else if (debugLines.Count > 0)
                {
                    result = result with { Restored = JoinNotes(result.Restored ?? string.Empty, $"Debug output still in: {DebugLocations(debugLines)}.") };
                }

                bool extraRound = checkPassed && !result.Done && !chargedSendBack;

                // A check that passes is not yet a step that is done: a model that did not write the code reads it against the step.
                string? findings = !IsTestsStep(step) && result.Done
                    ? await ReviewAcceptedStepAsync(plan, step, attempt, tier, model, change.Files, rung, round, cancellationToken)
                    : null;
                lastReviewFailed = findings is not null;
                if (findings is not null)
                {
                    string rejected = StepReview.RejectionMessage(findings);
                    result = new StepCompletion(false, rejected, rejected, result.Restored);
                }

                RecordFrozenTests(plan, step, attempt, tier, model, rung, round, frozenNow, restoredNow);
                long? verification = RecordCheck(plan, step, attempt, result, model.ModelNode);
                TimeSpan roundTime = _utcNow() - roundStarted;
                worked += roundTime;
                RoundOutcome outcome = await RecordRoundClassifiedAsync(plan, step, attempt, model,
                    result.Output ?? result.Message, result.Done, change.Files, rung, round, (int)Math.Ceiling(roundTime.TotalSeconds));

                // The kind of result the check gave, counted against the attempt's streak of the same infrastructure outcome.
                StuckDecision stuck = default;
                bool stuckInfra = false;
                if (_harness.StuckGuardEnabled)
                {
                    StepCompletion given = checkResult ?? result;
                    OutcomeClass checkClass = CheckOutcomeClass(given, checkTimedOut, textMayTellTimeLimit: true);
                    stuckInfra = OutcomeClassifier.IsInfra(checkClass);
                    stuck = ObserveStuck(plan.Id, step.Id, attempt, tier, model.Machine, model.ModelNode, rung, round,
                        OutcomeClassifier.TestRunFamily, checkClass, given.Output ?? given.Message, "the check");
                }

                if (result.Done)
                {
                    _tools.CommitStepDone(plan.Id, step.Id, Summarize(model.Summary));
                    _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckPassed, tier,
                        node: model.ModelNode ?? model.Machine,
                        detail: IsTestsStep(step) ? $"`{step.Verify}` failed on the new tests as required." : isFinalValidation ? $"Final validation passed: `{step.Verify}`." : $"`{step.Verify}` passed.",
                        modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round,
                        outcomeClass: CheckOutcomeName(result, checkTimedOut), seconds: checkClock.Elapsed.TotalSeconds);
                    if (isFinalValidation)
                    {
                        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FinalValidationPassed, tier,
                            node: model.ModelNode ?? model.Machine, detail: $"`{step.Verify}` passed on the final synced checkout.",
                            modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
                    }
                    _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.StepDone, tier,
                        detail: StepDoneDetail(plan, step, attempt, result.Restored));
                    RecordStepDone(plan, step, verification, model.ModelNode ?? model.Machine);
                    return true;
                }

                lastFailure = WithStrayNote(plan, step, result.Output ?? result.Message);
                if (restoredNow.Count > 0) lastFailure = $"{RestoredNote(restoredNow)}\n\n{lastFailure}";
                if (checkNote is not null)
                {
                    lastFailure = $"{lastFailure}\n\n{checkNote}";
                }
                if (typecheckNote is not null && !result.Done)
                {
                    lastFailure = $"{lastFailure}\n\n{typecheckNote}";
                }
                if (!result.Done && FailureHints.For(result.Output ?? result.Message, plan.WorkingDirectory) is { } failureHint)
                {
                    lastFailure = $"{lastFailure}\n\n{failureHint}";
                }

                if (EnvironmentBlockReason(lastFailure) is { } environmentReason)
                {
                    if (IsToolchainEnvironmentIssue(environmentReason))
                    {
                        (string? alternate, string detail) = await SelectRetryMachineAsync(plan, step, tier, cancellationToken);
                        if (alternate is not null)
                        {
                            workspaceOverride = alternate;
                            if (step.Machine is not null)
                            {
                                step = step with { Machine = alternate };
                                _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id,
                                    currentStep => currentStep with { Machine = alternate }));
                                plan = _store.Get(plan.Id)!;
                            }
                            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RecoveryRouted, tier,
                                node: null,
                                detail: $"The worker check reported a missing or incompatible runtime. {detail}",
                                modelNode: null, workspaceNode: alternate, rung: rung, round: round);

                            // The conversation so far was held on a machine whose toolchain cannot run the check: start
                            // a new one on the replacement, with what was tried. The round is in the log, so it counts.
                            roundsInRung++;
                            roundsTotal++;
                            session = null;
                            conversationOver = true;
                            continue;
                        }
                    }

                    ParkForEnvironment(plan, step, attempt, tier, model.ModelNode, lastFailure, environmentReason);
                    return false;
                }

                _store.AddEvent(plan.Id, step.Id, attempt,
                    step.Id == plan.Steps.Max(candidate => candidate.Id) ? RunEventKind.FinalValidationFailed : RunEventKind.CheckFailed,
                    tier, node: model.ModelNode ?? model.Machine, detail: lastFailure,
                    modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round,
                    outcomeClass: CheckOutcomeName(result, checkTimedOut), seconds: checkClock.Elapsed.TotalSeconds);
                plan = _store.Get(plan.Id)!;

                // The best state the project has been in so far is kept; a round that leaves it worse is undone before the
                // next one, so a repair loop cannot end up further from passing than it has been. A round whose own check passed
                // is left out: an extra round it was given (the whole-project check, debugging output) puts a message in its
                // completion, and that message is not a check output, so its failures are not a score the round can be judged by.
                rollback = null;
                if (!checkPassed && change.After is { } after && RoundScore.Of(outcome.Signature, result.Output ?? result.Message) is { } score)
                {
                    if (best is null || !score.IsWorseThan(best.Score))
                    {
                        best = new StepCheckpoint(rung, round, score, outcome.Signature.Value, outcome.Signature.Items, lastFailure, after);
                    }
                    else
                    {
                        rollback = await RollBackAsync(plan, step, attempt, tier, model, rung, round, score, outcome, best, cancellationToken);
                        if (rollback is not null)
                        {
                            lastFailure = best.Output;
                        }
                    }
                }

                lastRound = outcome;
                lastCheckOutput = result.Output ?? result.Message;
                // A round that left fewer failing names than any round before it is progress, and progress is not charged to
                // the rung (RepairLadder.Improved): the step climbs when rounds stop paying off, not because it used three.
                int? failingNow = outcome.Signature.Items.Count > 0 ? outcome.Signature.Items.Count : null;
                bool improved = RepairLadder.Improved(failingNow, bestFailing);
                if (failingNow is { } countNow && (bestFailing is null || countNow < bestFailing))
                {
                    bestFailing = countNow;
                }

                if (improved)
                {
                    _logger.LogInformation(
                        "Plan {PlanId} step {StepId} round {Round} left {Failing} failing, fewer than before: it does not use up the rung's rounds.",
                        plan.Id, step.Id, round, failingNow);
                }
                else if (!extraRound)
                {
                    // A round whose check hit the time limit, a crash or an open handle says little about the work: a few per attempt
                    // are not charged to the rung, so the ladder does not climb for what the environment did.
                    if (stuckInfra && unchargedRounds < _harness.StuckUnchargedRoundsPerAttempt)
                    {
                        unchargedRounds++;
                    }
                    else
                    {
                        roundsInRung++;
                    }
                }

                roundsTotal++;
                // An independent model rules on a frozen test the step disputed. A corrected test gives the rung its rounds back.
                TestRulingOutcome ruling = NoRuling;
                if (_testFirstMode == TestFirstMode.On && model.Dispute is not null)
                {
                    ruling = await RuleOnDisputeAsync(plan, step, attempt, tier, model, change.Files, result.Output ?? result.Message,
                        rung, round, cancellationToken);
                    plan = _store.Get(plan.Id) ?? plan;
                }

                // A test the step wrote itself may be the wrong side: after rounds in a row failing only on such tests, an
                // independent model rules on it. A step that only writes tests is left alone: its tests fail until the code exists.
                if (_harness.EnableArbiter && ruling.Note is null && step.Kind != "tests")
                {
                    string checkText = result.Output ?? result.Message;
                    IReadOnlyList<TestFileText> ownTests = ReadOwnTestFiles(plan, step);
                    ownTestRounds = OnlyOwnTestsFail(checkText, ownTests) ? ownTestRounds + 1 : 0;
                    if (ownTestRounds >= _harness.ArbiterAfterRounds)
                    {
                        ruling = await RuleOnOwnTestAsync(plan, step, attempt, tier, model, change.Files, checkText, ownTests, ownTestRounds,
                            rung, round, cancellationToken);
                        plan = _store.Get(plan.Id) ?? plan;
                        ownTestRounds = 0;
                    }
                }

                if (ruling.TestCorrected)
                {
                    // A checkpoint taken before the correction holds the old test, and undoing a later round would put it back.
                    roundsInRung = 0;
                    best = null;
                }

                // A correction that passes the check is verified by the next round without asking the step's model anything.
                verifyOnly = ruling.PassesNow;
                string checkTextNow = result.Output ?? result.Message;
                if (ruling.Note is not null)
                {
                    rulingNote = ruling.Note;
                    rulingLine = RulingFailure.Line(checkTextNow);
                }
                else if (rulingNote is not null && !RulingFailure.StillApplies(rulingLine, checkTextNow))
                {
                    // The failure the ruling was made for is gone and the check fails with another error: the note would send the
                    // worker after something that is no longer there (measured, 13 rounds). The ruling is not given again.
                    RecordRulingDropped(plan, step, attempt, tier, model, rung, round, rulingLine, RulingFailure.Line(checkTextNow));
                    rulingNote = null;
                    rulingLine = null;
                }

                if (rulingNote is not null) lastFailure = $"{rulingNote}\n\n{lastFailure}";

                // The same infrastructure outcome again and again gets a note in the next feedback; on the third the conversation ends and
                // the next round (a new attempt) starts fresh with the diagnosis first. The step is not parked here: the last attempt keeps
                // its conversation, and the ladder decides below, as always.
                bool endsConversation = stuck.Action == StuckAction.Stop && attempt < MaxAttemptsPerStep;
                if (stuck.Action == StuckAction.Note)
                {
                    lastFailure = $"{lastFailure}\n\n{stuck.Note}";
                }
                else if (stuck.Action == StuckAction.Stop)
                {
                    string diagnosis = endsConversation ? stuck.Note! : stuck.Note!.Replace(" " + StuckStepGuard.StopSentence, string.Empty, StringComparison.Ordinal);
                    lastFailure = $"{diagnosis}\n\n{lastFailure}";
                }

                // A worker that ran out of time on a round is not given the step's remaining time again when the hub may take it
                // over: the rescue starts at once (a worker-only plan keeps its worker, as before).
                bool hubRung = HubRungAvailable(step, hub, hubAllowed, model.ModelNode);
                bool tooSlow = model.TimedOut && hubRung && rung == RepairLadder.RequestedTierRung;
                // A rewrite that changed nothing (an answer that held no whole file) does not end the stage: the next one is asked afresh.
                RepairDecision decision = RepairLadder.Decide(rung, roundsInRung, RoundsAllowed(rewrite), !rewrite && (outcome.NoChange || tooSlow),
                    tooSlow && !outcome.NoChange ? "the worker ran out of time on this round" : NoChangeReason(outcome), hubRung);
                if (decision.Move != RepairMove.NextRound)
                {
                    (rung, roundsInRung, modelOverride, conversationOver, gaveUp, handover) = await MoveAsync(
                        plan, step, decision, rung, attempt, tier, model, modelOverride, workspaceOverride, hub, hubAllowed, cancellationToken);
                    if (conversationOver)
                    {
                        session = null;
                    }
                }

                if (endsConversation && !conversationOver && !gaveUp)
                {
                    conversationOver = true;
                    session = null;
                }

                // The call left behind by a stalled round may still be running in this conversation: the next round opens a new one.
                if (model.Stalled)
                {
                    session = IsTestsStep(step) ? _agent.OpenSession(PlanRunnerToolPolicy.TestWriterRole) : _agent.OpenSession();
                    conversation = session;
                }
            }

            if (gaveUp)
            {
                break;
            }
        }

        int attemptsUsed = _store.Get(plan.Id)?.Steps.FirstOrDefault(candidate => candidate.Id == step.Id)?.Attempts ?? 0;
        string rounds = $"{roundsTotal} round{(roundsTotal == 1 ? string.Empty : "s")} over {attemptsUsed} attempt{(attemptsUsed == 1 ? string.Empty : "s")}";
        string kept = best is null
            ? string.Empty
            : $" The project is left as it was after its best round (round {best.Round}, {best.Score.Describe()}).";
        if (lastUnverified == UnverifiedNoTestsRan)
        {
            ParkStep(plan, step, $"Its check ran no test after {rounds}.", "no-tests-ran",
                reason: $"Step {step.Id} ({step.Title}) was not done: after {rounds} its check still passed without running a single test (the test runner counted only a file, " +
                        "which happens when the test file registers no test), so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
            return false;
        }

        if (lastUnverified is not null)
        {
            bool testsOnly = lastUnverified == UnverifiedNoTest;
            ParkStep(plan, step, $"Did not do its work after {rounds}: {(testsOnly ? "no test file it names changed" : "nothing it names changed")}.", "no-change",
                reason: $"Step {step.Id} ({step.Title}) was not done: after {rounds} it still changed {(testsOnly ? "none of the test files it names" : "none of the files it names")}, " +
                        "and its check passes without that, so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
            return false;
        }

        if (lastReviewFailed)
        {
            ParkStep(plan, step, $"Its reviewer was not satisfied after {rounds}.{kept}", "review",
                reason: $"Step {step.Id} ({step.Title}) passed its check but a reviewer that did not write the code still found its requirements unmet after {rounds}: " +
                        $"every rung of the repair ladder had its rounds.{kept} The reviewer's findings are in the run log. Retry it, or skip it if the reviewer is wrong.");
            return false;
        }

        if (SuspectTestNames(plan, step, lastCheckOutput) is { } suspects)
        {
            string note = $"The model says the fixed test {suspects} is wrong, and the fixed tests still fail: look at the test.";
            ParkStep(plan, step, note, "test-suspect",
                reason: $"Step {step.Id} ({step.Title}) did not pass its check after {rounds}. {note}{kept}");
            return false;
        }

        ParkStep(plan, step, $"Did not pass its check after {rounds}.{kept}", "check-kept-failing",
            reason: $"Step {step.Id} ({step.Title}) did not pass its check after {rounds}: every rung of the repair ladder had its rounds.{kept}");
        return false;
    }
}
