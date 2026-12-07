namespace AgentFleet;

/// <summary>
/// The work and staging phases of one model attempt. The order they run in is set out in ModelAttemptRunner.AttemptRun.cs.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        // Snapshots the work, records the starting state, loads the file context, and stages the worker copy when there are workers.
        private async Task PrepareWorkspaceAsync()
        {
            _work = await _tools.SnapshotWorkAsync(_plan, _attemptCancellation.Token);
            // The starting state is recorded before the model is called and before the worker copy is staged (which heals the hub).
            _startingState.RecordStartingState(new StepAttempt(_plan, _step, _attempt, _tier),
                new AttemptPlacement(_machine, _modelMachine, _conversation.Rung, _conversation.Round), _work);
            _fileContext = await LoadAttemptFileContextAsync(_attemptCancellation.Token);

            // The worker is staged here, inside the try: the catch blocks read the flag and the worker this block sets.
            if (_services.Workers is not null)
            {
                if (string.IsNullOrWhiteSpace(_machine))
                {
                    throw new InvalidOperationException($"Worker workspace unavailable: no ready worker can serve the requested {_tier} tier.");
                }

                _stagingWorkerWorkspace = true;
                _frozenTests.HealFrozenHubCopies(_plan);
                _worker = await _services.Workers.StageAsync(_plan.ToWorkerScope(_step), _machine, _attemptCancellation.Token);
                _stagingWorkerWorkspace = false;
                SaveStagedBaseline(_machine, _worker);
                _store.AddEvent(_plan.Id,
                    RunEvents.ForStep(_step.Id, _attempt, _tier, RunEventKind.WorkspaceStaged, "Staged the project on this worker. File tools and this step's verification command run in that worker workspace.")
                        with { Node = _machine, ModelNode = _modelMachine, WorkspaceNode = _machine });
                // The mark says this round's changing tool calls are logged from here on (see RoundMadeNoChangingCall).
                _store.AddEvent(_plan.Id,
                    RunEvents.ForStep(_step.Id, _attempt, _tier, ToolCallLogKinds.ToolLoggedEvent, "Tool calls of this round are logged from here on, so a restart can tell whether the round changed anything.")
                        with { Node = _machine, ModelNode = _modelMachine, WorkspaceNode = _machine });
                await _environment.PrepareWorkerDependenciesAsync(_plan,
                    StepEventScope.For(new StepAttempt(_plan, _step, _attempt, _tier), _modelMachine, _machine, _conversation.Rung, _conversation.Round),
                    _worker, _attemptCancellation.Token);
                _editCheck = _conversation.Rewrite ? null : CreateEditCheck(_worker);
            }
        }

        // The staged files are the baseline a restart compares against, so a baseline that cannot be saved means the worker is not usable.
        private void SaveStagedBaseline(string machine, IWorkerWorkspaceSession worker)
        {
            try
            {
                _store.SaveWorkerBaseline(_plan.Id, _step.Id, _attempt, machine, worker.BaselineHashes());
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                throw new InvalidOperationException("Worker workspace unavailable: could not save the staged file baseline for restart recovery.", exception);
            }
        }

        // Records the step's task in the plan's context, and makes the run id that the journal request carries.
        private void PrepareAttemptContext()
        {
            // Everything the step's model does (routing, tool calls, decisions it pins) is recorded in the
            // plan's context under this step's task, and the router hands it the durable context for it.
            _contextId = _contexts.Of(_plan.Id);
            _contexts.AttemptStarted(_plan, _step, _attempt, _tier, _continuing);

            _runId = _continuing ? $"{_plan.Id}:{_step.Id}:{_attempt}:{_conversation.Round}" : $"{_plan.Id}:{_step.Id}:{_attempt}";
        }

        // The edit check runs the step's own check after each edit a worker model makes (see EditCheckGate). It needs a worker whose
        // files it can read and write as bytes, and a step with a check that may run. The test-first tests step writes tests that are allowed to
        // fail while they are written, so it is never checked this way.
        private EditCheckGate? CreateEditCheck(IWorkerWorkspaceSession worker)
        {
            PlanRecord plan = _plan;
            PlanStep step = _step;
            if (!_options.EditCheck.Enabled || _options.IsTestFirstTestsStep(step) || string.IsNullOrWhiteSpace(step.Verify) ||
                PlanRunnerToolPolicy.CommandRefusal(step.Verify) is not null || worker is not IEditCheckFiles files)
            {
                return null;
            }

            string command = step.Verify!;
            return new EditCheckGate(files, cancellationToken => _tools.RunFrozenTestsAsync(plan, command, cancellationToken),
                output => RoundScore.Of(PlanFailure.FailureSignature(output), output),
                _typecheck.RenameDue(plan, step) ?_options.EditCheck.ForARename() : _options.EditCheck,
                line => _logger.LogInformation("Plan {PlanId} step {StepId}: edit check: {Line}", plan.Id, step.Id, line));
        }

        // Returns the summary for the attempt's event, or null when no gate was made. Called once per attempt (the gate is cleared).
        private async Task<string?> FinishEditCheckAsync()
        {
            EditCheckGate? gate = _editCheck;
            if (gate is null) return null;
            EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
            string text = summary.Describe();
            _logger.LogInformation("Plan {PlanId} step {StepId} attempt {Attempt}: edit check finished: {Summary}", _plan.Id, _step.Id, _attempt, text);
            return $"Edit check: {text}";
        }
    }
}
