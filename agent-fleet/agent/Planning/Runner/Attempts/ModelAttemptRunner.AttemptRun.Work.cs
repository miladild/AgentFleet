namespace AgentFleet;

// The work and staging phases of one model attempt (see ModelAttemptRunner.AttemptRun.cs for the order).
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        // Snapshots the work, records the starting state, loads the file context, and stages the worker copy when there are workers.
        private async Task PrepareWorkspaceAsync()
        {
            _work = await _runner._tools.SnapshotWorkAsync(_plan, _attemptCancellation.Token);
            // The starting state is recorded before the model is called and before the worker copy is staged (which heals the hub).
            _runner._startingState.RecordStartingState(_plan, _step, _attempt, _tier, _machine, _modelMachine, _conversation.Rung, _conversation.Round, _work);
            _fileContext = await _runner.LoadAttemptFileContextAsync(_plan, _step, _machine, _modelMachine, _tier, _continuing, _conversation,
                _lastFailure, _attemptCancellation.Token);

            // The worker is staged here, inside the try: the catch blocks read the flag and the worker this block sets.
            if (_runner._services.Workers is not null)
            {
                if (string.IsNullOrWhiteSpace(_machine))
                {
                    throw new InvalidOperationException($"Worker workspace unavailable: no ready worker can serve the requested {_tier} tier.");
                }

                _stagingWorkerWorkspace = true;
                _runner._frozenTests.HealFrozenHubCopies(_plan);
                _worker = await _runner._services.Workers.StageAsync(_plan, _step, _machine, _attemptCancellation.Token);
                _stagingWorkerWorkspace = false;
                try
                {
                    _runner._store.SaveWorkerBaseline(_plan.Id, _step.Id, _attempt, _machine, _worker.BaselineHashes());
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("Worker workspace unavailable: could not save the staged file baseline for restart recovery.", exception);
                }
                _runner._store.AddEvent(_plan.Id,
                    RunEvents.ForStep(_step.Id, _attempt, _tier, RunEventKind.WorkspaceStaged, "Staged the project on this worker. File tools and this step's verification command run in that worker workspace.")
                        with { Node = _machine, ModelNode = _modelMachine, WorkspaceNode = _machine });
                // The mark says this round's changing tool calls are logged from here on (see RoundMadeNoChangingCall).
                _runner._store.AddEvent(_plan.Id,
                    RunEvents.ForStep(_step.Id, _attempt, _tier, ToolCallLogKinds.ToolLoggedEvent, "Tool calls of this round are logged from here on, so a restart can tell whether the round changed anything.")
                        with { Node = _machine, ModelNode = _modelMachine, WorkspaceNode = _machine });
                await _runner._environment.PrepareWorkerDependenciesAsync(_plan, _step, _attempt, _tier, _conversation.Rung, _conversation.Round, _machine!,
                    _modelMachine, _worker, _attemptCancellation.Token);
                _editCheck = _conversation.Rewrite ? null : _runner.CreateEditCheck(_plan, _step, _worker);
            }
        }

        // Records the step's task in the plan's context, and makes the run id that the journal request carries.
        private void PrepareAttemptContext()
        {
            // Everything the step's model does (routing, tool calls, decisions it pins) is recorded in the
            // plan's context under this step's task, and the router hands it the durable context for it.
            _contextId = _runner._contexts.Of(_plan.Id);
            _runner._contexts.AttemptStarted(_plan, _step, _attempt, _tier, _continuing);

            _runId = _continuing ? $"{_plan.Id}:{_step.Id}:{_attempt}:{_conversation.Round}" : $"{_plan.Id}:{_step.Id}:{_attempt}";
        }
    }
}
