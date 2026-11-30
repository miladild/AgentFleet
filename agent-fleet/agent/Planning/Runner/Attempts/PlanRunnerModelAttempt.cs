namespace AgentFleet;

// One model attempt: the conversation, its edit check and the check that follows.
internal sealed partial class PlanRunner
{
    // The edit check runs the step's own check after each edit a worker model makes (see EditCheckGate). It needs a worker whose
    // files it can read and write as bytes, and a step with a check that may run. A tests step writes tests that are allowed to
    // fail while they are written, so it is never checked this way.
    private EditCheckGate? CreateEditCheck(PlanRecord plan, PlanStep step, IWorkerWorkspaceSession worker)
    {
        if (!_options.EditCheck.Enabled || IsTestsStep(step) || step.Kind == "tests" || string.IsNullOrWhiteSpace(step.Verify) ||
            PlanRunnerToolPolicy.CommandRefusal(step.Verify) is not null || worker is not IEditCheckFiles files)
        {
            return null;
        }

        string command = step.Verify!;
        return new EditCheckGate(files, cancellationToken => _tools.RunFrozenTestsAsync(plan, command, cancellationToken),
            output => RoundScore.Of(PlanFailure.FailureSignature(output), output),
            RenameDue(plan, step) ? _options.EditCheck.ForARename() : _options.EditCheck,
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

    // The attempt's state and phases are in AttemptRun (PlanRunnerAttemptRun*.cs); this creates one and runs it.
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
        var run = new AttemptRun(this, plan, step, attempt, lastFailure, tier, parallelGroup, cancellationToken, workspaceOverride,
            modelMachineOverride, round, limit);
        return await run.RunAsync();
    }

    internal sealed record ModelAttemptResult(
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
