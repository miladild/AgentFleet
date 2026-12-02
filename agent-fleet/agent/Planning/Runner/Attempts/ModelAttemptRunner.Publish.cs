namespace AgentFleet;

/// <summary>
/// Bringing a model attempt's changes to the hub, and giving the worker the same files back.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        /// <summary>
        /// Brings the attempt's changes to the hub, puts back earlier work the attempt threw away, and gives the worker the
        /// same files. A sync that fails replaces the result and gives up the worker session.
        /// </summary>
        private async Task<ModelAttemptResult> PublishAttemptWorkAsync(ModelAttemptResult result)
        {
            try
            {
                // Publish this attempt before restoring earlier edits on the hub; then update the worker copy so
                // verification and any retry see the same project state as the canonical checkout.
                await SyncWorkerToHubAsync(result);
                await RestoreDiscardedWorkOnHubAsync();
                return await RefreshWorkerFromHubAsync(result);
            }
            catch (OperationCanceledException)
            {
                // A stop during a sync or a reconnect wait ends the publish here. The sync has finished by now (it was awaited), and the
                // result that would have handed the session on is not returned, so the session is given up here, and only here.
                _worker?.Dispose();
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Could not sync worker workspace for plan {PlanId} step {StepId}.", _plan.Id, _step.Id);
                _worker?.Dispose();
                return WorkspaceSyncFailure(exception);
            }
        }

        private async Task SyncWorkerToHubAsync(ModelAttemptResult result)
        {
            if (_worker is null)
            {
                return;
            }

            await _machines.SyncToHubWithReconnectAsync(new StepAttempt(_plan, _step, _attempt, _step.Tier), _worker, CancellationToken.None, _cancellationToken);
            _store.AddEvent(_plan.Id,
                RunEvents.ForStep(_step.Id, _attempt, _tier, RunEventKind.WorkspaceSynced, "Synced worker file changes to the hub checkout before verification.")
                    with { Node = _machine, ModelNode = result.ModelNode ?? _modelMachine, WorkspaceNode = _machine });
            _store.DeleteWorkerBaseline(_plan.Id, _step.Id, _attempt);
        }

        private async Task RestoreDiscardedWorkOnHubAsync()
        {
            if (_work is null)
            {
                return;
            }

            IReadOnlyList<string> restored = await _tools.RestoreDiscardedWorkAsync(_store.Get(_plan.Id) ?? _plan, _acceptance.EarlierWorkOnly(_plan, _step, _work), CancellationToken.None);
            if (restored.Count == 0)
            {
                return;
            }

            string files = string.Join(", ", restored);
            _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} threw away earlier work; put back {Files}.", _plan.Id, _step.Id, _attempt, files);
            _store.AddEvent(_plan.Id,
                RunEvents.ForStep(_step.Id, _attempt, _tier, RunEventKind.WorkRestored, $"Put back {files}: work of an earlier step that this attempt deleted or reset with git."));
        }

        private async Task<ModelAttemptResult> RefreshWorkerFromHubAsync(ModelAttemptResult result)
        {
            if (_worker is null)
            {
                return result;
            }

            await _machines.RefreshFromHubWithReconnectAsync(new StepAttempt(_plan, _step, _attempt, _step.Tier), _worker, CancellationToken.None, _cancellationToken);
            return result with { Workspace = _worker };
        }

        private ModelAttemptResult WorkspaceSyncFailure(Exception exception)
        {
            string failure = $"Worker workspace unavailable: changes from {_machine ?? "the selected worker"} could not be synced to the hub: {exception.Message}";
            _store.AddEvent(_plan.Id,
                RunEvents.ForStep(_step.Id, _attempt, _tier, RunEventKind.ModelFailed, failure)
                    with { Node = _machine, ModelNode = _modelMachine ?? _services.Journal?.ActualNode, WorkspaceNode = _machine });
            return new ModelAttemptResult(_step.Id, string.Empty, failure, ShouldVerify: false, WorkspaceFailure: failure,
                Machine: _machine, ModelNode: _modelMachine ?? _services.Journal?.ActualNode);
        }
    }
}
