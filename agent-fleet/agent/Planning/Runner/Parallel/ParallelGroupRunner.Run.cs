namespace AgentFleet;

// The run of one parallel group: its state and its phases. The judging of each first attempt is in ParallelGroupRunner.Run.Judge.cs.
internal sealed partial class ParallelGroupRunner
{
    /// <summary>
    /// The run of one parallel group. The values it carries between phases are fields: the first attempt of each step, the retries
    /// queued by the judging, the steps that failed, the steps entered, and the first exception that escaped an attempt.
    /// RunAsync calls one method per phase, in the order the phases happen.
    /// </summary>
    private sealed partial class ParallelGroupRun
    {
        private readonly ParallelGroupRunner _runner;
        private readonly StepRunner _stepRunner;
        private readonly PlanRecord _plan;
        private readonly IReadOnlyList<PlanStep> _steps;
        private readonly CancellationToken _cancellationToken;
        private readonly ModelAttemptResult?[] _firstAttempts;
        private readonly List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)> _retry = [];
        private readonly List<PlanStep> _failedSteps = [];
        private readonly List<PlanStep> _entered = [];
        private Exception? _escaped;

        public ParallelGroupRun(ParallelGroupRunner runner, StepRunner stepRunner, PlanRecord plan, IReadOnlyList<PlanStep> steps,
            CancellationToken cancellationToken)
        {
            _runner = runner;
            _stepRunner = stepRunner;
            _plan = plan;
            _steps = steps;
            _cancellationToken = cancellationToken;
            _firstAttempts = new ModelAttemptResult?[steps.Count];
        }

        // Only the first model attempt runs concurrently. The runner waits for every edit to finish,
        // then verifies each step in order. Any retries run sequentially, and project-wide checks
        // cannot race ongoing edits.
        // An attempt that throws outside its own handling does not cost the others their results: they are still checked
        // and recorded, and only then is the exception raised again.
        // Each first attempt holds a worker session (see ModelAttemptResult.Workspace). A session is disposed once its
        // attempt has been handled, and any session still held when the group ends early (an exception or a cancellation)
        // is disposed in the finally. A retry stages a session of its own, so it never receives one of these.
        public async Task<bool> RunAsync()
        {
            try
            {
                await EnterStepsAsync();
                await RunFirstAttemptsAsync();
                await JudgeFirstAttemptsAsync();
                ThrowEscapedAttempt();
            }
            finally
            {
                ReleaseUnhandledSessions();
                LeaveEnteredSteps();
            }

            await RunRetriesAsync();
            return ReportGroup();
        }

        // Every step of the group takes or keeps its starting state, one after another, before any first attempt writes into the project.
        private async Task EnterStepsAsync()
        {
            foreach (PlanStep groupStep in _steps)
            {
                await _runner._startingState.EnterStepAsync(_plan, groupStep, 1, _cancellationToken);
                _entered.Add(groupStep);
            }
        }

        // The first attempts of the group run side by side. Each one that throws records its exception and leaves the others running.
        private async Task RunFirstAttemptsAsync()
        {
            // What went wrong with each step is read once, from the run log as it stands when the group starts.
            Dictionary<int, string> lastFailures = LastStepFailures.Read(_runner._store.Get(_plan.Id)!);
            await Task.WhenAll(_steps.Select(async (step, index) =>
            {
                try
                {
                    _firstAttempts[index] = await _runner._modelAttempts.RunAsync(_plan, step, 1, lastFailures.GetValueOrDefault(step.Id), step.Tier, parallelGroup: true, cancellationToken: _cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Interlocked.CompareExchange(ref _escaped, exception, null);
                }
            }));
        }

        // The first attempts are judged one at a time, in step order; a step whose attempt threw has nothing to judge.
        private async Task JudgeFirstAttemptsAsync()
        {
            foreach (int index in Enumerable.Range(0, _steps.Count).OrderBy(i => _steps[i].Id))
            {
                ModelAttemptResult? attempt = _firstAttempts[index];
                if (attempt is null)
                {
                    continue;
                }

                await JudgeFirstAttemptAsync(index, attempt);
            }
        }

        // No retry is started after an unexpected failure. The step whose attempt threw is still running, and the plan queue
        // marks it failed as it does for any other unexpected stop.
        private void ThrowEscapedAttempt()
        {
            if (_escaped is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_escaped);
            }
        }

        // Attempts whose results were never handled (the group ended first) still hold their sessions.
        private void ReleaseUnhandledSessions()
        {
            foreach (ModelAttemptResult? attempt in _firstAttempts)
            {
                attempt?.Workspace?.Dispose();
            }
        }

        // The steps are marked as stopped once their first attempts are handled, so a retry compares with that state. Only the
        // steps that were entered: a step the group did not reach keeps the mark it already had.
        private void LeaveEnteredSteps()
        {
            foreach (PlanStep groupStep in _entered)
            {
                _runner._startingState.LeaveStep(_plan.Id, groupStep.Id);
            }
        }

        // Queued steps run one at a time, in step order, each from the current plan record.
        private async Task RunRetriesAsync()
        {
            foreach ((int stepId, string failure, int firstAttempt, string? modelOverride, string? workspaceOverride, IStepSession? session) in _retry.OrderBy(item => item.StepId))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                PlanRecord current = _runner._store.Get(_plan.Id)!;
                PlanStep step = current.Steps.Single(candidate => candidate.Id == stepId);
                if (!await _stepRunner.RunAsync(current, step, _cancellationToken, firstAttempt,
                    previousFailure: failure, deferPlanBlock: true, initialModelOverride: modelOverride,
                    initialWorkspaceOverride: workspaceOverride, continuingSession: session))
                {
                    _failedSteps.Add(step);
                }
            }
        }

        // A parked step is not the end of the plan: the rest goes on. Only a harder stop (the run deadline) ends it here.
        private bool ReportGroup()
        {
            PlanRecord afterGroup = _runner._store.Get(_plan.Id)!;
            PlanStep[] hardStops = _failedSteps
                .Select(failed => afterGroup.Steps.First(step => step.Id == failed.Id))
                .Where(failed => failed.Status == StepStatus.Failed)
                .ToArray();
            if (hardStops.Length == 0)
            {
                return true;
            }

            _runner._store.Update(_plan.Id, current => current with { Status = PlanStatus.Blocked });
            foreach (PlanStep failed in hardStops)
            {
                _runner._parking.AddBlockedEvent(_plan.Id, failed, failed.Note);
            }

            return false;
        }
    }
}
