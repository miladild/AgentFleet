namespace AgentFleet;

/// <summary>
/// Decides what a step interrupted by a restart may carry on with: reconciles its worker edits, and blocks the plan when a
/// step cannot safely be run again. The reconcile, verify and analysis parts are in the InterruptedStepRecovery.*.cs files.
/// </summary>
internal sealed partial class InterruptedStepRecovery
{
    private readonly IWorkerRunStore _store;
    private readonly PlanStepCompletion _completion;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunContexts _contexts;
    private readonly MachineAssignment _machines;
    private readonly StepStartingState _startingState;
    private readonly StepBaselines _baselines;
    private readonly RoundRecorder _rounds;
    private readonly StepParking _parking;
    private readonly ChangedFilesLog _changedFiles;

    /// <summary>Takes the runner's core, its step history and recording, the machine assignment and the step parking it needs.</summary>
    public InterruptedStepRecovery(PlanRunnerCore core, StepHistory history, StepRecording recording, MachineAssignment machines, StepParking parking)
    {
        _store = core.Store;
        _completion = core.Tools.Completion;
        _logger = core.Logger;
        _options = core.Options;
        _services = core.Services;
        _contexts = recording.Contexts;
        _machines = machines;
        _startingState = history.StartingState;
        _baselines = history.Baselines;
        _rounds = recording.Rounds;
        _parking = parking;
        _changedFiles = recording.ChangedFiles;
    }

    /// <summary>
    /// What a restart left behind. Returns the plan to carry on with, or null when it is now blocked because a step cannot
    /// safely be run again.
    /// </summary>
    internal async Task<PlanRecord?> RecoverAsync(string planId, PlanRecord plan, CancellationToken cancellationToken)
    {
        // An interrupted worker attempt is reconciled against the hashes captured at staging. Never infer
        // that an edit is safe from event ordering alone, and never overwrite a conflicting worker copy.
        PlanStep? unsafeInterrupted = plan.Steps.FirstOrDefault(step => step.Status == StepStatus.Running &&
            HasUnsyncedInterruptedWorkspace(plan, step));
        string? recoveryBlock = null;
        if (unsafeInterrupted is not null)
        {
            recoveryBlock = await ReconcileInterruptedStepAsync(planId, plan, unsafeInterrupted, cancellationToken);
            plan = _store.Get(planId)!;
        }

        PlanStep? unsafeReplay = plan.Steps.FirstOrDefault(step => step.Status == StepStatus.Running && (!step.RetrySafe || _options.IsTestFirstTestsStep(step)) &&
            HasInterruptedAttempt(plan, step));
        if (recoveryBlock is null && unsafeReplay is null)
        {
            return plan;
        }

        PlanStep blockedStep = recoveryBlock is not null ? unsafeInterrupted! : unsafeReplay!;
        string reason = recoveryBlock ?? ReplayBlockReason(blockedStep);
        await BlockPlanAsync(new PlanStepBlock(planId, plan, blockedStep, reason), enteredNow: recoveryBlock is null, cancellationToken);
        return null;
    }

    private async Task<string?> ReconcileInterruptedStepAsync(string planId, PlanRecord plan, PlanStep step, CancellationToken cancellationToken)
    {
        // The interrupted step's starting state is checked before its worker edits are reconciled, and marked as stopped after.
        await _startingState.EnterStepAsync(plan, step, Math.Max(1, step.Attempts), cancellationToken);
        try
        {
            return await ReconcileInterruptedWorkspaceAsync(plan, step, cancellationToken);
        }
        finally
        {
            _startingState.LeaveStep(planId, step.Id);
        }
    }

    private string ReplayBlockReason(PlanStep step) => _options.IsTestFirstTestsStep(step)
        ? "The tests step was interrupted and its original change baseline is unavailable; review it before retrying."
        : $"Step {step.Id} is not marked safe to replay after a backend restart. Its workspace was preserved; review the changes, then approve the plan to continue.";

    private async Task BlockPlanAsync(PlanStepBlock block, bool enteredNow, CancellationToken cancellationToken)
    {
        (string planId, PlanRecord plan, PlanStep blockedStep, string reason) = block;
        // A step blocked here was not entered by the reconcile above, so its starting state is checked and marked now: a change made
        // while it is blocked is then noticed when it is retried, and a change made while the runner was down is not charged to it.
        if (enteredNow)
        {
            await _startingState.EnterStepAsync(plan, blockedStep, Math.Max(1, blockedStep.Attempts), cancellationToken);
        }

        _store.Update(planId, current => PlanRunTransitions.FailStepAndBlockPlan(current, blockedStep.Id, reason));
        if (enteredNow)
        {
            _startingState.LeaveStep(planId, blockedStep.Id);
        }

        _parking.AddBlockedEvent(planId, blockedStep, reason);
        await _changedFiles.RecordAsync(planId);
    }
}
