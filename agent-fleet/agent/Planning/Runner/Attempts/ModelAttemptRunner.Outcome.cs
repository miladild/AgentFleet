namespace AgentFleet;

/// <summary>
/// What is written down when a model attempt starts and ends, and the result of one that failed.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    /// <summary>The run-log kind of the line that says, for one round, how long the model spent reading the prompt and writing the answer.</summary>
    private const string ModelTimingsKind = "model-timings";

    /// <summary>The run-log kind of the line that says a repair round was ended for reading without writing (HarnessOptions.EnableBudgetFilter).</summary>
    private const string ReadBudgetKind = "read-budget-ended";

    /// <summary>
    /// The run-log kind of the line that says a round was ended because the same tests kept failing after edits (see EditLoopWatch).
    /// Not a hang: the converging-retry rule does not read it.
    /// </summary>
    internal const string EditLoopKind = "edit-loop-ended";

    private sealed partial class AttemptRun
    {
        // The run log of a model call that answered: how it ended, its timings and whether reading ended it.
        private void RecordModelEnded(string summary, TimeSpan elapsed, string? editCheckNote)
        {
            string? viaNode = RunText.ViaNode(summary);
            string? node = _modelMachine ?? viaNode ?? _services.Journal?.ActualNode;
            StepEventScope at = RoundScope(_modelMachine ?? viaNode, _machine);
            _store.AddEvent(at.PlanId, at.Event(RunEventKind.AttemptEnded,
                $"Model finished after {(int)elapsed.TotalSeconds} s: {RunText.Summarize(summary)}{(editCheckNote is null ? string.Empty : " " + editCheckNote)}")
                with { Node = node });
            if (_activity.DescribeModelCalls() is { } modelTimings)
            {
                _store.AddEvent(at.PlanId, at.Event(ModelTimingsKind, modelTimings) with { Node = node });
            }

            if (_activity.EndedForReads)
            {
                _store.AddEvent(at.PlanId, at.Event(ReadBudgetKind,
                    $"The round was ended after {_options.Harness.EndAfterReads} read calls in a row without an edit.")
                    with { Node = _modelMachine ?? viaNode });
            }

            if (_activity.EndedForEditLoop)
            {
                _store.AddEvent(at.PlanId, at.Event(EditLoopKind,
                    $"The round was ended after {_options.Harness.EditLoopAfterRuns} test runs failed on the same tests with edits in between: " +
                    $"{string.Join(", ", _activity.EditLoopNames.Take(5))}{(_activity.EditLoopNames.Count > 5 ? $", and {_activity.EditLoopNames.Count - 5} more" : string.Empty)}. " +
                    "The next round starts a new conversation.")
                    with { Node = _modelMachine ?? viaNode });
            }
        }

        // The result of an attempt that ran out of time, or of a model call that got no reply.
        private ModelAttemptResult TimedOutAttempt(bool attemptCancelled)
        {
            // Whatever the model managed to change is still worth checking below.
            _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} timed out.", _plan.Id, _step.Id, _attempt);
            // The attempt's own timer did not fire: one model call got no reply within the network timeout (a worker that
            // makes 11 tokens a second is silent for minutes while it writes a file). The message names that cause, and not the
            // attempt's time limit, so a call that went silent is not reported as one that ran out of time.
            string failure = !attemptCancelled
                ? $"A model call got no reply within {MachineAssignment.Duration(_services.Fleet?.NetworkTimeout ?? TimeSpan.FromMinutes(15))}: what it was writing was too long to finish, and is lost."
                : _limit is null
                    ? $"The attempt ran out of time after {MachineAssignment.Duration(_attemptTime.Duration)}."
                    : $"The attempt was stopped after {MachineAssignment.Duration(_limit.Duration)} because {_limit.Reason}.";
            StepEventScope at = RoundScope(_modelMachine, _machine);
            _store.AddEvent(at.PlanId, at.Event(RunEventKind.TimedOut, failure) with { Node = _modelMachine ?? _services.Journal?.ActualNode });
            return new ModelAttemptResult(_step.Id, string.Empty, failure, ShouldVerify: true, Workspace: _stage.Worker, Machine: _machine,
                ModelNode: _modelMachine ?? _services.Journal?.ActualNode, WorkBefore: _stage.Work, TimedOut: true,
                ToolCalls: _activity.ToolCalls, EditToolCalled: _activity.EditToolCalled);
        }

        // The result of a round whose model stopped answering.
        private ModelAttemptResult StalledAttempt(ModelStalledException stalled)
        {
            // A timed-out round like any other: its check runs and the ladder decides. The call that was left behind may still
            // be running, so the conversation is not carried on (see the round loop).
            _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt}: the model stopped answering for {Limit}.",
                _plan.Id, _step.Id, _attempt, stalled.Limit);
            string failure = $"The model stopped answering for {MachineAssignment.Duration(stalled.Limit)}; this round is counted as failed.";
            StepEventScope at = RoundScope(_modelMachine, _machine);
            _store.AddEvent(at.PlanId, at.Event(RunEventKind.TimedOut, failure) with { Node = _modelMachine ?? _services.Journal?.ActualNode });
            return new ModelAttemptResult(_step.Id, string.Empty, failure, ShouldVerify: true, Workspace: _stage.Worker, Machine: _machine,
                ModelNode: _modelMachine ?? _services.Journal?.ActualNode, WorkBefore: _stage.Work, TimedOut: true, Stalled: true,
                ToolCalls: _activity.ToolCalls, EditToolCalled: _activity.EditToolCalled);
        }

        // The result of an attempt whose worker could not be staged or whose model call failed.
        private ModelAttemptResult FailedAttempt(Exception exception)
        {
            bool workspaceUnavailable = _stage.Staging ||
                exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase);
            string failure = workspaceUnavailable
                ? exception.Message.StartsWith("Worker workspace unavailable:", StringComparison.OrdinalIgnoreCase)
                    ? exception.Message
                    : $"Worker workspace unavailable: staging on {_machine ?? "the selected worker"} failed ({exception.GetType().Name}: {exception.Message})."
                : $"The model call failed: {exception.Message}";
            if (workspaceUnavailable)
                _logger.LogWarning(exception, "Plan {PlanId} step {StepId} attempt {Attempt}: worker workspace staging failed on {Machine}.",
                    _plan.Id, _step.Id, _attempt, _machine);
            else
                _logger.LogWarning(exception, "Plan {PlanId} step {StepId} attempt {Attempt}: the model call failed.",
                    _plan.Id, _step.Id, _attempt);
            string? journalNode = _services.Journal?.ActualNode;
            StepEventScope at = RoundScope(_modelMachine ?? journalNode, _machine);
            _store.AddEvent(at.PlanId, at.Event(workspaceUnavailable ? RunEventKind.WorkspaceFailed : RunEventKind.ModelFailed, failure)
                with { Node = workspaceUnavailable ? _machine : journalNode });
            string? workspaceFailure = workspaceUnavailable ? failure : null;
            return new ModelAttemptResult(_step.Id, string.Empty, failure, ShouldVerify: false, Transient: MachineAssignment.IsTransient(exception),
                WorkspaceFailure: workspaceFailure, Machine: _machine, ModelNode: _modelMachine ?? _services.Journal?.ActualNode,
                ReroutableWorkspaceFailure: _stage.Staging && MachineAssignment.IsWorkerTransportFailure(exception),
                FailureException: exception, WorkBefore: _stage.Work);
        }
    }
}
