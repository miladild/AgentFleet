namespace AgentFleet;

// Bringing a model attempt's changes to the hub.
internal sealed partial class ModelAttemptRunner
{
    /// <summary>
    /// Brings the attempt's changes to the hub, puts back earlier work the attempt threw away, and gives the worker the
    /// same files. A sync that fails replaces the result and gives up the worker session.
    /// </summary>
    private async Task<ModelAttemptResult> PublishAttemptWorkAsync(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine,
        string? modelMachine, IWorkerWorkspaceSession? worker, PlanTools.WorkSnapshot? work, ModelAttemptResult result,
        CancellationToken cancellationToken)
    {
        try
        {
            // Publish this attempt before restoring earlier edits on the hub; then update the worker copy so
            // verification and any retry see the same project state as the canonical checkout.
            if (worker is not null)
            {
                await _machines.SyncToHubWithReconnectAsync(plan, step, attempt, worker, CancellationToken.None, cancellationToken);
                _store.AddEvent(plan.Id,
                    RunEvents.ForStep(step.Id, attempt, tier, RunEventKind.WorkspaceSynced, "Synced worker file changes to the hub checkout before verification.")
                        with { Node = machine, ModelNode = result.ModelNode ?? modelMachine, WorkspaceNode = machine });
                _store.DeleteWorkerBaseline(plan.Id, step.Id, attempt);
            }

            if (work is not null)
            {
                IReadOnlyList<string> restored = await _tools.RestoreDiscardedWorkAsync(_store.Get(plan.Id) ?? plan, _acceptance.EarlierWorkOnly(plan, step, work), CancellationToken.None);
                if (restored.Count > 0)
                {
                    string files = string.Join(", ", restored);
                    _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} threw away earlier work; put back {Files}.", plan.Id, step.Id, attempt, files);
                    _store.AddEvent(plan.Id,
                        RunEvents.ForStep(step.Id, attempt, tier, RunEventKind.WorkRestored, $"Put back {files}: work of an earlier step that this attempt deleted or reset with git."));
                }
            }

            if (worker is not null)
            {
                await _machines.RefreshFromHubWithReconnectAsync(plan, step, attempt, worker, CancellationToken.None, cancellationToken);
                result = result with { Workspace = worker };
            }
        }
        catch (OperationCanceledException)
        {
            // A stop during a sync or a reconnect wait ends the publish here. The sync has finished by now (it was awaited), and the
            // result that would have handed the session on is not returned, so the session is given up here, and only here.
            worker?.Dispose();
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "Could not sync worker workspace for plan {PlanId} step {StepId}.", plan.Id, step.Id);
            worker?.Dispose();
            string failure = $"Worker workspace unavailable: changes from {machine ?? "the selected worker"} could not be synced to the hub: {exception.Message}";
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, attempt, tier, RunEventKind.ModelFailed, failure)
                    with { Node = machine, ModelNode = modelMachine ?? _services.Journal?.ActualNode, WorkspaceNode = machine });
            result = new ModelAttemptResult(step.Id, string.Empty, failure, ShouldVerify: false, WorkspaceFailure: failure,
                Machine: machine, ModelNode: modelMachine ?? _services.Journal?.ActualNode);
        }

        return result;
    }
}
