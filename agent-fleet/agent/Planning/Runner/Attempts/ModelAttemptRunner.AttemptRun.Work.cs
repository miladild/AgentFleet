namespace AgentFleet;

/// <summary>
/// The work and staging phases of one model attempt. The order they run in is set out in ModelAttemptRunner.AttemptRun.cs; the
/// staging itself is in WorkerStager.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        // Snapshots the work, records the starting state, loads the file context, and stages the worker copy when there are workers.
        private Task PrepareWorkspaceAsync() =>
            _stage.PrepareAsync(
                new WorkerStageInput(_plan, _step, _attempt, _tier, _machine, _modelMachine, _conversation, _continuing, _lastFailure),
                _attemptCancellation.Token);

        // Records the step's task in the plan's context, and makes the run id that the journal request carries.
        private void PrepareAttemptContext()
        {
            // Everything the step's model does (routing, tool calls, decisions it pins) is recorded in the
            // plan's context under this step's task, and the router hands it the durable context for it.
            _contextId = _collaborators.Contexts.Of(_plan.Id);
            _collaborators.Contexts.AttemptStarted(_plan, _step, _attempt, _tier, _continuing);

            _runId = _continuing ? $"{_plan.Id}:{_step.Id}:{_attempt}:{_conversation.Round}" : $"{_plan.Id}:{_step.Id}:{_attempt}";
        }

        // Returns the summary for the attempt's event, or null when no gate was made. Called once per attempt (the gate is cleared).
        private Task<string?> FinishEditCheckAsync() => _stage.FinishEditCheckAsync(_plan, _step, _attempt);
    }
}
