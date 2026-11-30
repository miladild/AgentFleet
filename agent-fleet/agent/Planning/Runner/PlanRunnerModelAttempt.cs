namespace AgentFleet;

// One model attempt: the conversation, its edit check and the check that follows.
internal sealed partial class PlanRunner
{
    // The edit check runs the step's own check after each edit a worker model makes (see EditCheckGate). It needs a worker whose
    // files it can read and write as bytes, and a step with a check that may run. A tests step writes tests that are allowed to
    // fail while they are written, so it is never checked this way.
    private EditCheckGate? CreateEditCheck(PlanRecord plan, PlanStep step, IWorkerWorkspaceSession worker)
    {
        if (!_editCheck.Enabled || IsTestsStep(step) || step.Kind == "tests" || string.IsNullOrWhiteSpace(step.Verify) ||
            PlanRunnerToolPolicy.CommandRefusal(step.Verify) is not null || worker is not IEditCheckFiles files)
        {
            return null;
        }

        string command = step.Verify!;
        return new EditCheckGate(files, cancellationToken => _tools.RunFrozenTestsAsync(plan, command, cancellationToken),
            output => RoundScore.Of(PlanFailure.FailureSignature(output), output),
            RenameDue(plan, step) ? _editCheck.ForARename() : _editCheck,
            line => _logger.LogInformation("Plan {PlanId} step {StepId}: edit check: {Line}", plan.Id, step.Id, line));
    }

    // Returns the summary for the attempt's event, or null when no gate was made. Called once per attempt (the gate is cleared).
    private async Task<string?> FinishEditCheckAsync(EditCheckGate? gate, PlanRecord plan, PlanStep step, int attempt)
    {
        if (gate is null) return null;
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        string text = summary.Describe();
        _logger.LogInformation("Plan {PlanId} step {StepId} attempt {Attempt}: edit check finished: {Summary}", plan.Id, step.Id, attempt, text);
        return $"Edit check: {text}";
    }

    private async Task<ModelAttemptResult> RunModelAttemptAsync(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        string? lastFailure,
        string tier,
        bool parallelGroup,
        CancellationToken cancellationToken,
        string? workspaceOverride = null,
        string? modelMachineOverride = null,
        RoundContext? round = null,
        CallLimit? limit = null)
    {
        // A model call belongs to a conversation. The first attempt of a parallel group opens its own.
        RoundContext conversation = round ?? new RoundContext(_agent.OpenSession(), RepairLadder.RequestedTierRung, 1);
        bool continuing = conversation.RepairMessage is not null;
        _logger.LogInformation(
            "Plan {PlanId} step {StepId} ({Title}): attempt {Attempt}, rung {Rung} round {Round} on the {Tier} tier{Parallel}.",
            plan.Id,
            step.Id,
            step.Title,
            attempt,
            conversation.Rung,
            conversation.Round,
            tier,
            parallelGroup ? " (parallel group)" : string.Empty);

        (plan, step) = ClaimAttemptStep(plan, step, attempt);

        (string? machine, string? retryRoute) = await ChooseAttemptMachineAsync(plan, step, tier, continuing, workspaceOverride, cancellationToken);

        if (_workerWorkspaces is not null && machine is null)
        {
            try
            {
                machine = await _machines.SelectWorkspaceMachineAsync(plan, step, tier, cancellationToken);
            }
            catch (InvalidOperationException exception) when (exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase))
            {
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.AttemptStarted, tier, detail: exception.Message,
                    rung: conversation.Rung, round: conversation.Round);
                return new ModelAttemptResult(step.Id, string.Empty, exception.Message, ShouldVerify: false,
                    WorkspaceFailure: exception.Message,
                    ReroutableWorkspaceFailure: MachineAssignment.IsWorkerSelectionTemporarilyUnavailable(exception.Message),
                    Session: conversation.Session);
            }
        }

        string attemptDetail = AttemptStartDetail(conversation, continuing, retryRoute, lastFailure, attempt);
        string? fallbackHub = _fleetOptions?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;

        // Climbing to the hub is the decision of the repair ladder (see RunStepAsync), passed in as the model machine.
        string? modelMachine = modelMachineOverride ?? ModelMachineFor(_modeService?.Mode, step.Machine, machine, fallbackHub);
        if (IsTestsStep(step))
        {
            TestsWriterRoute writer = RouteTestsWriter(plan, step, fallbackHub);
            modelMachine = writer.ModelMachine;
            if (writer.HubDeclined)
            {
                tier = FleetTiers.Heavy;
                attemptDetail += " The test writer hub is not allowed by recovery scope or fleet mode; using the heavy tier in the same worker workspace.";
                if (modelMachine is null)
                    return new ModelAttemptResult(step.Id, string.Empty, "No non-hub heavy-tier test writer is configured.", ShouldVerify: false, Machine: machine);
            }
        }

        LogFleetModeChange(plan.Id, step.Id, attempt);
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.AttemptStarted, tier, node: modelMachine, detail: attemptDetail,
            modelNode: modelMachine, workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptCancellation.CancelAfter(limit?.Duration ?? _attemptTimeout);
        PlanTools.WorkSnapshot? work = null;
        IWorkerWorkspaceSession? worker = null;
        bool stagingWorkerWorkspace = false;
        ModelAttemptResult result = new(step.Id, string.Empty, null, ShouldVerify: false, Machine: machine, ModelNode: modelMachine);
        // A round that goes on from a failed check, or a fresh conversation with a brief, is a repair round (see StepToolActivity.RepairRound).
        var activity = new StepToolActivity { RepairRound = conversation.RepairMessage is not null || !string.IsNullOrEmpty(conversation.Brief) };
        var stall = new ModelStallWatch(StallLimit, StallGrace);
        activity.Observed = (toolName, command) =>
        {
            stall.Progress();
            // Only a worker round is reconciled after a restart, so only a worker round's changing calls go to the run log.
            if (worker is not null && !ReadOnlyTools.Contains(toolName))
            {
                _store.AddEvent(plan.Id, step.Id, attempt, ChangingToolEvent, tier, machine, command is null ? toolName : $"{toolName}: {command}",
                    modelNode: modelMachine, workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
            }
        };
        if (_harness.StuckGuardEnabled)
        {
            activity.StuckGuard = (family, outcome, output) => ObserveStuck(plan.Id, step.Id, attempt, tier, machine, modelMachine,
                conversation.Rung, conversation.Round, family, outcome, output, "a test command the model ran");
        }

        EditCheckGate? editCheck = null;
        string? editCheckNote = null;
        bool cancelledAttempt = false;
        try
        {
            work = await _tools.SnapshotWorkAsync(plan, attemptCancellation.Token);
            // The starting state is recorded before the model is called and before the worker copy is staged (which heals the hub).
            RecordStartingState(plan, step, attempt, tier, machine, modelMachine, conversation.Rung, conversation.Round, work);
            string fileContext = await LoadAttemptFileContextAsync(plan, step, machine, modelMachine, tier, continuing, conversation,
                lastFailure, attemptCancellation.Token);

            // The worker is staged here, inside the try: the catch blocks read the flag and the worker this block sets.
            if (_workerWorkspaces is not null)
            {
                if (string.IsNullOrWhiteSpace(machine))
                {
                    throw new InvalidOperationException($"Worker workspace unavailable: no ready worker can serve the requested {tier} tier.");
                }

                stagingWorkerWorkspace = true;
                HealFrozenHubCopies(plan);
                worker = await _workerWorkspaces.StageAsync(plan, step, machine, attemptCancellation.Token);
                stagingWorkerWorkspace = false;
                try
                {
                    _store.SaveWorkerBaseline(plan.Id, step.Id, attempt, machine, worker.BaselineHashes());
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("Worker workspace unavailable: could not save the staged file baseline for restart recovery.", exception);
                }
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceStaged, tier, machine,
                    "Staged the project on this worker. File tools and this step's verification command run in that worker workspace.",
                    modelNode: modelMachine, workspaceNode: machine);
                // The mark says this round's changing tool calls are logged from here on (see RoundMadeNoChangingCall).
                _store.AddEvent(plan.Id, step.Id, attempt, ToolLoggedEvent, tier, machine,
                    "Tool calls of this round are logged from here on, so a restart can tell whether the round changed anything.",
                    modelNode: modelMachine, workspaceNode: machine);
                await PrepareWorkerDependenciesAsync(plan, step, attempt, tier, conversation.Rung, conversation.Round, machine!,
                    modelMachine, worker, attemptCancellation.Token);
                editCheck = conversation.Rewrite ? null : CreateEditCheck(plan, step, worker);
            }

            // Everything the step's model does (routing, tool calls, decisions it pins) is recorded in the
            // plan's context under this step's task, and the router hands it the durable context for it.
            string? contextId = ContextFor(plan.Id);
            if (_recorder is not null && contextId is not null && !continuing)
            {
                _recorder.AttemptStarted(contextId, plan, step, attempt, tier);
            }

            string runId = continuing ? $"{plan.Id}:{step.Id}:{attempt}:{conversation.Round}" : $"{plan.Id}:{step.Id}:{attempt}";
            // A rewrite is sent on its own: no record of the plan is put into it.
            using IDisposable? scope = _journal is not null && contextId is not null && !conversation.Rewrite
                ? _journal.Push(new FleetRequestIdentity(contextId, runId, "plan-runner", FleetPlanContext.StepTaskId(plan.Id, step.Id)))
                : null;
            // dispute_test is offered to an ordinary step while frozen tests are in play, and a dispute from any other reply is not read.
            bool disputeOffered = !IsTestsStep(step) && _testFirstMode == TestFirstMode.On && plan.FrozenTests is { Count: > 0 };
            bool webOffered = !conversation.Rewrite && WebLookupOffered(plan, step);
            if (webOffered)
            {
                RecordWebLookupOffered(plan, step, attempt, tier, machine, modelMachine, conversation);
            }

            activity.WebLookup = (toolName, target) => _store.AddEvent(plan.Id, step.Id, attempt, WebLookupEvent, tier, machine,
                $"{toolName}: {Cut(target, WebLookupDetailCharacters)}", modelNode: modelMachine, workspaceNode: machine,
                rung: conversation.Rung, round: conversation.Round);
            StepAgentReply reply;
            using IDisposable? hubScope = worker is null ? HubFrozenScopeFor(plan) : null;
            using (IDisposable? workerScope = worker?.Enter())
            {
                // The edit check looks at each file edit the model makes; the context is ambient for the model call only.
                using IDisposable? editCheckScope = editCheck is null ? null : EditCheckContext.Push(editCheck);
                string message = PrepareAttemptMessage(plan, step, attempt, lastFailure, fileContext, parallelGroup, contextId,
                    retryRoute, machine, worker, conversation, activity, disputeOffered, webOffered);

                Task<StepAgentReply> call = conversation.VerifyOnly
                    ? Task.FromResult(new StepAgentReply("No model round: the corrected test passes the check.", 0, false))
                    : conversation.Session.SendAsync(
                        message,
                        tier,
                        modelMachine,
                        attemptCancellation.Token);
                reply = await stall.WaitAsync(call, attemptCancellation, cancellationToken);
                if (conversation.Rewrite && !conversation.VerifyOnly)
                {
                    reply = await WriteRewriteAsync(plan, step, attempt, tier, machine, modelMachine, conversation.Rung, conversation.Round,
                        reply, attemptCancellation.Token);
                }
            }
            editCheckNote = await FinishEditCheckAsync(editCheck, plan, step, attempt);
            editCheck = null;
            string summary = reply.Text;

            RecordModelEnded(plan, step, attempt, tier, machine, modelMachine, conversation, summary, stopwatch.Elapsed, editCheckNote, activity);

            result = SucceededAttempt(step, reply, summary, machine, modelMachine, worker, work, disputeOffered);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = TimedOutAttempt(plan, step, attempt, tier, machine, modelMachine, conversation, attemptCancellation.IsCancellationRequested, limit, work,
                worker, activity);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run was stopped: this attempt throws and returns nothing, so the session is disposed in the finally below.
            cancelledAttempt = true;
            throw;
        }
        catch (ModelStalledException stalled)
        {
            result = StalledAttempt(plan, step, attempt, tier, machine, modelMachine, conversation, stalled, work, worker, activity);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result = FailedAttempt(plan, step, attempt, tier, machine, modelMachine, conversation, exception, stagingWorkerWorkspace, work);
        }
        finally
        {
            // The edit check ends with the attempt however it ended (a timeout or a failure too), and before the sync below sends
            // the worker's files to the hub: a run left worse than its best state goes back to that state first.
            if (editCheck is not null)
            {
                await FinishEditCheckAsync(editCheck, plan, step, attempt);
                editCheck = null;
            }

            try
            {
                result = await PublishAttemptWorkAsync(plan, step, attempt, tier, machine, modelMachine, worker, work, result, cancellationToken);
            }
            finally
            {
                // Publishing needs the session, so it is disposed only after it; a stopped attempt gives no result to dispose it.
                if (cancelledAttempt) worker?.Dispose();
            }
        }

        // A stalled round gives up its conversation: the call left behind must not be sent another message.
        return result.Stalled ? result : result with { Session = conversation.Session };
    }

    private sealed record ModelAttemptResult(
        int StepId,
        string Summary,
        string? Failure,
        bool ShouldVerify,
        bool Transient = false,
        IWorkerWorkspaceSession? Workspace = null,
        string? WorkspaceFailure = null,
        string? Machine = null,
        string? ModelNode = null,
        bool ReroutableWorkspaceFailure = false,
        int ToolCalls = 0,
        bool EditToolCalled = false,
        int? LoopGuardNotes = null,
        PlanTools.WorkSnapshot? WorkBefore = null,
        Exception? FailureException = null,
        IStepSession? Session = null,
        ModelBlocker? Blocker = null,
        bool TimedOut = false,
        TestDisputeCall? Dispute = null,
        bool Stalled = false);
}
