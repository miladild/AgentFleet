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

        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
        PlanRecord? claimed = _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id, s => s with
        {
            Status = StepStatus.Running,
            Attempts = Math.Max(s.Attempts, attempt),
            StartedUtc = s.StartedUtc ?? startedUtc
        }));
        if (claimed is not null)
        {
            plan = claimed;
            step = claimed.Steps.Single(candidate => candidate.Id == step.Id);
        }

        string? machine = workspaceOverride ?? step.Machine;
        string? retryRoute = null;
        if (machine is null && !continuing && HasPriorAttempt(plan.Id, step.Id))
        {
            (machine, retryRoute) = await SelectRetryMachineAsync(plan, step, tier, cancellationToken);

            // "Could not move off this machine" is true of most retries (a fleet has one worker per tier) and means
            // nothing to the model; the note is for the log and the prompt only when the workspace really moved.
            if (machine is null)
            {
                retryRoute = null;
            }
        }

        if (_workerWorkspaces is not null && machine is null)
        {
            try
            {
                machine = await SelectWorkspaceMachineAsync(plan, step, tier, cancellationToken);
            }
            catch (InvalidOperationException exception) when (exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase))
            {
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.AttemptStarted, tier, detail: exception.Message,
                    rung: conversation.Rung, round: conversation.Round);
                return new ModelAttemptResult(step.Id, string.Empty, exception.Message, ShouldVerify: false,
                    WorkspaceFailure: exception.Message,
                    ReroutableWorkspaceFailure: IsWorkerSelectionTemporarilyUnavailable(exception.Message),
                    Session: conversation.Session);
            }
        }

        string attemptDetail = conversation.VerifyOnly
            ? $"Round {conversation.Round}: the corrected test passes the check, so the step is checked again without asking its model."
            : conversation.Rewrite
            ? $"Round {conversation.Round}: the step's files are asked for whole, with what the check printed."
            : continuing
            ? $"Round {conversation.Round}: the output of the failed check goes back into the same conversation."
            : retryRoute ?? (string.IsNullOrWhiteSpace(lastFailure)
                ? string.Empty
                : attempt > 1 ? "Retrying with the previous failure; the requested task tier is unchanged." : "Picking up after the stop, with the last failure.");
        string? fallbackHub = _fleetOptions?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;

        // Climbing to the hub is the decision of the repair ladder (see RunStepAsync), passed in as the model machine.
        string? modelMachine = modelMachineOverride ?? ModelMachineFor(_modeService?.Mode, step.Machine, machine, fallbackHub);
        if (IsTestsStep(step))
        {
            string? writer = _testWriterNode?.Invoke() ?? fallbackHub;
            bool hubDeclined = writer is not null && string.Equals(writer, fallbackHub, StringComparison.OrdinalIgnoreCase) && !HubRescueAllowed(plan, step);
            modelMachine = hubDeclined
                ? _fleetOptions?.Nodes.FirstOrDefault(node => !node.Fallback && !node.Vision && node.Tier == FleetTiers.Heavy)?.Name
                : writer;
            if (hubDeclined)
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
        try
        {
            SnapshotFilesToCreate(plan, step);
            work = await _tools.SnapshotWorkAsync(plan, attemptCancellation.Token);
            // A follow-up message needs no file contents: the conversation has the task, and the files are one tool call away. A
            // brief with the packet shows the files as they are now, so it needs no second copy of them either. A retry on a
            // small window gets none: its first message is never shortened, and the files it reads can be.
            int? answerWindow = ContextWindowOf(modelMachine ?? machine, tier);
            string fileContext = continuing || conversation.BriefIsPacket || lastFailure is not null && SmallWindow(answerWindow)
                ? string.Empty
                : await LoadStepFileContextAsync(plan, step,
                    MachineProfile.StepFileCharacterBudget(answerWindow, MaxStepContextCharacters),
                    attemptCancellation.Token);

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
            if (webOffered && !(_store.Get(plan.Id)?.Events ?? []).Any(runEvent =>
                    runEvent.Kind == WebLookupOfferedEvent && runEvent.StepId == step.Id && runEvent.Attempt == attempt))
            {
                _store.AddEvent(plan.Id, step.Id, attempt, WebLookupOfferedEvent, tier, machine,
                    "web_search and web_fetch are offered to the step's model from this round, because its check keeps failing.",
                    modelNode: modelMachine, workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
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
                bool addStepGuidance = conversation.RepairMessage is null &&
                    _stepGuidance && PlanStepGuidance.AppliesTo(step.Files);
                if (addStepGuidance)
                {
                    _logger.LogInformation("Step guidance added to step {StepId} of plan {PlanId}", step.Id, plan.Id);
                }

                // The brief is read by the prompt providers, so what a tests step adds to it has to be in the data they get.
                string? stepBrief = IsTestsStep(step) ? PlanTestsStepPrompt.Append(conversation.Brief, plan.Requirements) : conversation.Brief;
                // A brief with the packet shows what the check printed, so the prompt does not print it above the brief as well.
                if (conversation.BriefIsPacket && webOffered)
                {
                    stepBrief = $"{WebLookupNote}\n\n{stepBrief}";
                }

                conversation.Session.OfferDispute(disputeOffered);
                conversation.Session.OfferWebLookup(webOffered);
                conversation.Session.TrackActivity(activity);
                // The note about the web tools goes into the failure a new conversation is given, which the prompt and its
                // providers both read (they place their sections by the prompt's own text), and after a follow-up message.
                string? failure = webOffered && lastFailure is not null ? $"{WebLookupNote}\n\n{lastFailure}" : lastFailure;
                conversation.Session.ConfigurePrompt(conversation.RepairMessage is null
                    ? new PlanStepPromptData(plan, step, attempt, failure, fileContext, parallelGroup,
                        contextId is not null, retryRoute, worker is not null, machine, worker?.Platform,
                        stepBrief, _stepGuidance, conversation.BriefIsPacket)
                    : null);
                string message = conversation.RepairMessage is { } repair
                    ? webOffered ? $"{repair}\n\n{WebLookupNote}" : repair
                    : BuildPrompt(plan, step, attempt, failure, fileContext, parallelGroup,
                        durableContext: contextId is not null, retryRoute: retryRoute,
                        workerWorkspace: worker is not null, workerMachine: machine, workerPlatform: worker?.Platform,
                        brief: stepBrief, stepGuidance: _stepGuidance);
                if (conversation.Rewrite)
                {
                    conversation.Session.CapAnswer(FileRewrite.AnswerTokens);
                }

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

            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.AttemptEnded, tier, modelMachine ?? ViaNode(summary) ?? _journal?.ActualNode,
                $"Model finished after {(int)stopwatch.Elapsed.TotalSeconds} s: {Summarize(summary)}{(editCheckNote is null ? string.Empty : " " + editCheckNote)}",
                modelNode: modelMachine ?? ViaNode(summary), workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
            if (activity.DescribeModelCalls() is { } modelTimings)
            {
                _store.AddEvent(plan.Id, step.Id, attempt, ModelTimingsKind, tier, modelMachine ?? ViaNode(summary) ?? _journal?.ActualNode, modelTimings,
                    modelNode: modelMachine ?? ViaNode(summary), workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
            }

            if (activity.EndedForReads)
            {
                _store.AddEvent(plan.Id, step.Id, attempt, ReadBudgetKind, tier, modelMachine ?? ViaNode(summary),
                    $"The round was ended after {_harness.EndAfterReads} read calls in a row without an edit.",
                    modelNode: modelMachine ?? ViaNode(summary), workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
            }

            result = new ModelAttemptResult(step.Id, summary, null, ShouldVerify: true, Workspace: worker, Machine: machine,
                ModelNode: modelMachine ?? ViaNode(summary) ?? _journal?.ActualNode, ToolCalls: reply.ToolCalls,
                EditToolCalled: reply.EditToolCalled, LoopGuardNotes: reply.LoopGuardNotes, WorkBefore: work,
                Blocker: CheckAudit.BlockerFrom(reply),
                Dispute: disputeOffered ? TestDispute.DisputeFrom(reply) : null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Whatever the model managed to change is still worth checking below.
            _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} timed out.", plan.Id, step.Id, attempt);
            // The attempt's own timer did not fire: one model call got no reply within the network timeout (a worker that
            // makes 11 tokens a second is silent for minutes while it writes a file). It used to be reported as "ran out of
            // time after 20 minutes" although it had run for 12 and 9, and answered with the hint about a hung command.
            string failure = !attemptCancellation.IsCancellationRequested
                ? $"A model call got no reply within {Duration(_fleetOptions?.NetworkTimeout ?? TimeSpan.FromMinutes(15))}: what it was writing was too long to finish, and is lost."
                : limit is null
                    ? $"The attempt ran out of time after {_attemptTimeout.TotalMinutes:0} minutes."
                    : $"The attempt was stopped after {Duration(limit.Duration)} because {limit.Reason}.";
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.TimedOut, tier, modelMachine ?? _journal?.ActualNode, failure,
                modelNode: modelMachine, workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
            result = new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: true, Workspace: worker, Machine: machine,
                ModelNode: modelMachine ?? _journal?.ActualNode, WorkBefore: work, TimedOut: true,
                ToolCalls: activity.ToolCalls, EditToolCalled: activity.EditToolCalled);
        }
        catch (ModelStalledException stalled)
        {
            // A timed-out round like any other: its check runs and the ladder decides. The call that was left behind may still
            // be running, so the conversation is not carried on (see the round loop).
            _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt}: the model stopped answering for {Limit}.",
                plan.Id, step.Id, attempt, stalled.Limit);
            string failure = $"The model stopped answering for {Duration(stalled.Limit)}; this round is counted as failed.";
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.TimedOut, tier, modelMachine ?? _journal?.ActualNode, failure,
                modelNode: modelMachine, workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
            result = new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: true, Workspace: worker, Machine: machine,
                ModelNode: modelMachine ?? _journal?.ActualNode, WorkBefore: work, TimedOut: true, Stalled: true,
                ToolCalls: activity.ToolCalls, EditToolCalled: activity.EditToolCalled);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            bool workspaceUnavailable = stagingWorkerWorkspace ||
                exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase);
            string failure = workspaceUnavailable
                ? exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase)
                    ? exception.Message
                    : $"Worker workspace unavailable: staging on {machine ?? "the selected worker"} failed ({exception.GetType().Name}: {exception.Message})."
                : $"The model call failed: {exception.Message}";
            if (workspaceUnavailable)
                _logger.LogWarning(exception, "Plan {PlanId} step {StepId} attempt {Attempt}: worker workspace staging failed on {Machine}.",
                    plan.Id, step.Id, attempt, machine);
            else
                _logger.LogWarning(exception, "Plan {PlanId} step {StepId} attempt {Attempt}: the model call failed.",
                    plan.Id, step.Id, attempt);
            _store.AddEvent(plan.Id, step.Id, attempt,
                workspaceUnavailable ? RunEventKind.WorkspaceFailed : RunEventKind.ModelFailed,
                tier, workspaceUnavailable ? machine : _journal?.ActualNode, failure,
                modelNode: modelMachine ?? _journal?.ActualNode, workspaceNode: machine,
                rung: conversation.Rung, round: conversation.Round);
            string? workspaceFailure = workspaceUnavailable ? failure : null;
            result = new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: false, Transient: IsTransient(exception),
                WorkspaceFailure: workspaceFailure, Machine: machine, ModelNode: modelMachine ?? _journal?.ActualNode,
                ReroutableWorkspaceFailure: stagingWorkerWorkspace && IsWorkerTransportFailure(exception),
                FailureException: exception, WorkBefore: work);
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
                // Publish this attempt before restoring earlier edits on the hub; then update the worker copy so
                // verification and any retry see the same project state as the canonical checkout.
                if (worker is not null)
                {
                    await SyncToHubWithReconnectAsync(plan, step, attempt, worker, CancellationToken.None, cancellationToken);
                    _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceSynced, tier, machine,
                        "Synced worker file changes to the hub checkout before verification.",
                        modelNode: result.ModelNode ?? modelMachine, workspaceNode: machine);
                    _store.DeleteWorkerBaseline(plan.Id, step.Id, attempt);
                }

                if (work is not null)
                {
                    IReadOnlyList<string> restored = await _tools.RestoreDiscardedWorkAsync(_store.Get(plan.Id) ?? plan, EarlierWorkOnly(plan, step, work), CancellationToken.None);
                    if (restored.Count > 0)
                    {
                        string files = string.Join(", ", restored);
                        _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} threw away earlier work; put back {Files}.", plan.Id, step.Id, attempt, files);
                        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkRestored, tier,
                            detail: $"Put back {files}: work of an earlier step that this attempt deleted or reset with git.");
                    }
                }

                if (worker is not null)
                {
                    await RefreshFromHubWithReconnectAsync(plan, step, attempt, worker, CancellationToken.None, cancellationToken);
                    result = result with { Workspace = worker };
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Could not sync worker workspace for plan {PlanId} step {StepId}.", plan.Id, step.Id);
                worker?.Dispose();
                string failure = $"Worker workspace unavailable: changes from {machine ?? "the selected worker"} could not be synced to the hub: {exception.Message}";
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.ModelFailed, tier, machine, failure,
                    modelNode: modelMachine ?? _journal?.ActualNode, workspaceNode: machine);
                result = new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: false, WorkspaceFailure: failure,
                    Machine: machine, ModelNode: modelMachine ?? _journal?.ActualNode);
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
