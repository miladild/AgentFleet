namespace AgentFleet;

// What is written down when a model attempt starts and ends, and the result of one that failed.
internal sealed partial class ModelAttemptRunner
{
    /// <summary>The run-log kind of the line that says, for one round, how long the model spent reading the prompt and writing the answer.</summary>
    private const string ModelTimingsKind = "model-timings";

    /// <summary>The run-log kind of the line that says a repair round was ended for reading without writing (HarnessOptions.EnableBudgetFilter).</summary>
    private const string ReadBudgetKind = "read-budget-ended";

    /// <summary>What the run log says about why this attempt or round starts.</summary>
    private static string AttemptStartDetail(RoundContext conversation, bool continuing, string? retryRoute, string? lastFailure, int attempt)
    {
        return conversation.VerifyOnly
            ? $"Round {conversation.Round}: the corrected test passes the check, so the step is checked again without asking its model."
            : conversation.Rewrite
            ? $"Round {conversation.Round}: the step's files are asked for whole, with what the check printed."
            : continuing
            ? $"Round {conversation.Round}: the output of the failed check goes back into the same conversation."
            : retryRoute ?? (string.IsNullOrWhiteSpace(lastFailure)
                ? string.Empty
                : attempt > 1 ? "Retrying with the previous failure; the requested task tier is unchanged." : "Picking up after the stop, with the last failure.");
    }

    /// <summary>The run log of a model call that answered: how it ended, its timings and whether reading ended it.</summary>
    private void RecordModelEnded(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        RoundContext conversation, string summary, TimeSpan elapsed, string? editCheckNote, StepToolActivity activity)
    {
        string? viaNode = RunText.ViaNode(summary);
        string? node = modelMachine ?? viaNode ?? _services.Journal?.ActualNode;
        StepEventScope at = StepEventScope.For(plan, step, attempt, tier, modelMachine ?? viaNode, machine, conversation.Rung, conversation.Round);
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.AttemptEnded,
            $"Model finished after {(int)elapsed.TotalSeconds} s: {RunText.Summarize(summary)}{(editCheckNote is null ? string.Empty : " " + editCheckNote)}")
            with { Node = node });
        if (activity.DescribeModelCalls() is { } modelTimings)
        {
            _store.AddEvent(at.PlanId, at.Event(ModelTimingsKind, modelTimings) with { Node = node });
        }

        if (activity.EndedForReads)
        {
            _store.AddEvent(at.PlanId, at.Event(ReadBudgetKind,
                $"The round was ended after {_options.Harness.EndAfterReads} read calls in a row without an edit.")
                with { Node = modelMachine ?? viaNode });
        }
    }

    /// <summary>The result of an attempt that ran out of time, or of a model call that got no reply.</summary>
    private ModelAttemptResult TimedOutAttempt(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        RoundContext conversation, bool attemptCancelled, CallLimit? limit, PlanTools.WorkSnapshot? work, IWorkerWorkspaceSession? worker,
        StepToolActivity activity)
    {
        // Whatever the model managed to change is still worth checking below.
        _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} timed out.", plan.Id, step.Id, attempt);
        // The attempt's own timer did not fire: one model call got no reply within the network timeout (a worker that
        // makes 11 tokens a second is silent for minutes while it writes a file). It used to be reported as "ran out of
        // time after 20 minutes" although it had run for 12 and 9, and answered with the hint about a hung command.
        string failure = !attemptCancelled
            ? $"A model call got no reply within {MachineAssignment.Duration(_services.Fleet?.NetworkTimeout ?? TimeSpan.FromMinutes(15))}: what it was writing was too long to finish, and is lost."
            : limit is null
                ? $"The attempt ran out of time after {_options.AttemptTimeout.TotalMinutes:0} minutes."
                : $"The attempt was stopped after {MachineAssignment.Duration(limit.Duration)} because {limit.Reason}.";
        StepEventScope at = StepEventScope.For(plan, step, attempt, tier, modelMachine, machine, conversation.Rung, conversation.Round);
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TimedOut, failure) with { Node = modelMachine ?? _services.Journal?.ActualNode });
        return new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: true, Workspace: worker, Machine: machine,
            ModelNode: modelMachine ?? _services.Journal?.ActualNode, WorkBefore: work, TimedOut: true,
            ToolCalls: activity.ToolCalls, EditToolCalled: activity.EditToolCalled);
    }

    /// <summary>The result of a round whose model stopped answering.</summary>
    private ModelAttemptResult StalledAttempt(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        RoundContext conversation, ModelStalledException stalled, PlanTools.WorkSnapshot? work, IWorkerWorkspaceSession? worker,
        StepToolActivity activity)
    {
        // A timed-out round like any other: its check runs and the ladder decides. The call that was left behind may still
        // be running, so the conversation is not carried on (see the round loop).
        _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt}: the model stopped answering for {Limit}.",
            plan.Id, step.Id, attempt, stalled.Limit);
        string failure = $"The model stopped answering for {MachineAssignment.Duration(stalled.Limit)}; this round is counted as failed.";
        StepEventScope at = StepEventScope.For(plan, step, attempt, tier, modelMachine, machine, conversation.Rung, conversation.Round);
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TimedOut, failure) with { Node = modelMachine ?? _services.Journal?.ActualNode });
        return new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: true, Workspace: worker, Machine: machine,
            ModelNode: modelMachine ?? _services.Journal?.ActualNode, WorkBefore: work, TimedOut: true, Stalled: true,
            ToolCalls: activity.ToolCalls, EditToolCalled: activity.EditToolCalled);
    }

    /// <summary>The result of an attempt whose worker could not be staged or whose model call failed.</summary>
    private ModelAttemptResult FailedAttempt(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        RoundContext conversation, Exception exception, bool stagingWorkerWorkspace, PlanTools.WorkSnapshot? work)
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
        string? journalNode = _services.Journal?.ActualNode;
        StepEventScope at = StepEventScope.For(plan, step, attempt, tier, modelMachine ?? journalNode, machine, conversation.Rung, conversation.Round);
        _store.AddEvent(at.PlanId, at.Event(workspaceUnavailable ? RunEventKind.WorkspaceFailed : RunEventKind.ModelFailed, failure)
            with { Node = workspaceUnavailable ? machine : journalNode });
        string? workspaceFailure = workspaceUnavailable ? failure : null;
        return new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: false, Transient: MachineAssignment.IsTransient(exception),
            WorkspaceFailure: workspaceFailure, Machine: machine, ModelNode: modelMachine ?? _services.Journal?.ActualNode,
            ReroutableWorkspaceFailure: stagingWorkerWorkspace && MachineAssignment.IsWorkerTransportFailure(exception),
            FailureException: exception, WorkBefore: work);
    }
}
