namespace AgentFleet;

/// <summary>What the publish of one attempt's work needs to know about the attempt.</summary>
/// <param name="Plan">The plan the attempt belongs to.</param>
/// <param name="Step">The step the attempt worked on.</param>
/// <param name="Attempt">The attempt's number.</param>
/// <param name="Tier">The tier the attempt ran on.</param>
/// <param name="Work">The snapshot of the work taken before the attempt, or null when none was taken.</param>
/// <param name="Worker">The worker workspace session, or null when the step ran on the hub.</param>
/// <param name="Machine">The machine of the workspace.</param>
/// <param name="ModelMachine">The machine the model ran on.</param>
/// <param name="JournalNode">Reads the node the request journal saw the model call reach, read only when a failure is logged.</param>
internal sealed record AttemptPublishRequest(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, WorkSnapshot? Work,
    IWorkerWorkspaceSession? Worker, string? Machine, string? ModelMachine, Func<string?> JournalNode);

/// <summary>Brings a model attempt's changes to the hub, and gives the worker the same files back.</summary>
internal sealed class WorkPublisher
{
    private readonly IWorkerRunStore _store;
    private readonly PlanWorkSnapshots _snapshots;
    private readonly ILogger _logger;
    private readonly MachineAssignment _machines;
    private readonly StepAcceptance _acceptance;

    /// <summary>Makes a publisher over the store, the tools, the machine assignment and the acceptance check the attempts share.</summary>
    public WorkPublisher(IWorkerRunStore store, PlanWorkSnapshots snapshots, ILogger logger, MachineAssignment machines, StepAcceptance acceptance)
    {
        _store = store;
        _snapshots = snapshots;
        _logger = logger;
        _machines = machines;
        _acceptance = acceptance;
    }

    /// <summary>
    /// Brings the attempt's changes to the hub, puts back earlier work the attempt threw away, and gives the worker the
    /// same files. A sync that fails replaces the result and gives up the worker session.
    /// </summary>
    public async Task<ModelAttemptResult> PublishAsync(AttemptPublishRequest request, ModelAttemptResult result, CancellationToken cancellationToken)
    {
        try
        {
            // Publish this attempt before restoring earlier edits on the hub; then update the worker copy so
            // verification and any retry see the same project state as the canonical checkout.
            await SyncWorkerToHubAsync(request, result, cancellationToken);
            await RestoreDiscardedWorkOnHubAsync(request);
            return await RefreshWorkerFromHubAsync(request, result, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // A stop during a sync or a reconnect wait ends the publish here. The sync has finished by now (it was awaited), and the
            // result that would have handed the session on is not returned, so the session is given up here, and only here.
            request.Worker?.Dispose();
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "Could not sync worker workspace for plan {PlanId} step {StepId}.", request.Plan.Id, request.Step.Id);
            request.Worker?.Dispose();
            return WorkspaceSyncFailure(request, exception);
        }
    }

    private async Task SyncWorkerToHubAsync(AttemptPublishRequest request, ModelAttemptResult result, CancellationToken cancellationToken)
    {
        if (request.Worker is null)
        {
            return;
        }

        (PlanRecord plan, PlanStep step, int attempt) = (request.Plan, request.Step, request.Attempt);
        await _machines.SyncToHubWithReconnectAsync(new StepAttempt(plan, step, attempt, step.Tier), request.Worker, CancellationToken.None, cancellationToken);
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, attempt, request.Tier, RunEventKind.WorkspaceSynced, "Synced worker file changes to the hub checkout before verification.")
                with { Node = request.Machine, ModelNode = result.ModelNode ?? request.ModelMachine, WorkspaceNode = request.Machine });
        _store.DeleteWorkerBaseline(plan.Id, step.Id, attempt);
    }

    private async Task RestoreDiscardedWorkOnHubAsync(AttemptPublishRequest request)
    {
        if (request.Work is null)
        {
            return;
        }

        (PlanRecord plan, PlanStep step, int attempt) = (request.Plan, request.Step, request.Attempt);
        IReadOnlyList<string> restored = await _snapshots.RestoreDiscardedWorkAsync(_store.Get(plan.Id) ?? plan, _acceptance.EarlierWorkOnly(plan, step, request.Work), CancellationToken.None);
        if (restored.Count == 0)
        {
            return;
        }

        string files = string.Join(", ", restored);
        _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} threw away earlier work; put back {Files}.", plan.Id, step.Id, attempt, files);
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, attempt, request.Tier, RunEventKind.WorkRestored, $"Put back {files}: work of an earlier step that this attempt deleted or reset with git."));
    }

    private async Task<ModelAttemptResult> RefreshWorkerFromHubAsync(AttemptPublishRequest request, ModelAttemptResult result, CancellationToken cancellationToken)
    {
        if (request.Worker is null)
        {
            return result;
        }

        // The sync just before read every worker file, and only hub-side restores ran since, so only the files that differ go up.
        await _machines.RefreshFromHubWithReconnectAsync(new StepAttempt(request.Plan, request.Step, request.Attempt, request.Step.Tier), request.Worker,
            CancellationToken.None, cancellationToken, changedOnly: true);
        return result with { Workspace = request.Worker };
    }

    private ModelAttemptResult WorkspaceSyncFailure(AttemptPublishRequest request, Exception exception)
    {
        string failure = $"Worker workspace unavailable: changes from {request.Machine ?? "the selected worker"} could not be synced to the hub: {exception.Message}";
        string? modelNode = request.ModelMachine ?? request.JournalNode();
        _store.AddEvent(request.Plan.Id,
            RunEvents.ForStep(request.Step.Id, request.Attempt, request.Tier, RunEventKind.ModelFailed, failure)
                with { Node = request.Machine, ModelNode = modelNode, WorkspaceNode = request.Machine });
        return new ModelAttemptResult(request.Step.Id, string.Empty, failure, ShouldVerify: false, WorkspaceFailure: failure,
            Machine: request.Machine, ModelNode: request.ModelMachine ?? request.JournalNode());
    }
}
