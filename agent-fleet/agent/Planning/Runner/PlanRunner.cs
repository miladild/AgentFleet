namespace AgentFleet;

/// <summary>
/// Executes an approved plan without a chat open, one step at a time. Measured with the fleet's
/// own models: when the plan was handed to the model to carry out, the standard worker wrote the
/// files but never reported the step done, drifted from the plan (Jest instead of the node:test
/// the plan named), and gave up with advice. So the loop is code, not the model's discretion:
///
///  - the model gets one step and only that step, with the files, the plan's goal, what earlier
///    steps did, and how its work will be checked;
///  - when the model stops, the runner itself runs the step's verify command;
///  - a failure goes back to the model with the real output at the step's original tier;
///  - everything is persisted after every step, so a restart resumes where it left off, and the
///    plan card shows live progress for whoever looks in the morning.
/// One plan runs at a time. Within an approved plan, explicitly grouped independent steps may share the
/// machines concurrently when their files and ready routing tiers are disjoint.
/// </summary>
internal sealed partial class PlanRunner
{
    /// <summary>Called as soon as a run can be stopped. Tests press Stop here.</summary>
    internal Action<string>? RunClaimed { get; set; }

    private readonly FleetPlanStore _store;
    private readonly ILogger _logger;
    private readonly PlanRunnerClock _clock;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunQueue _queue = new();
    private readonly ChangedFilesLog _changedFiles;
    private readonly InterruptedStepRecovery _recovery;
    private readonly RunLifecycle _lifecycle;
    private readonly StepRunner _stepRunner;
    private readonly CheckHealer _healer;
    private readonly StepParking _parking;
    private readonly ParallelGroupRunner _parallel;
    private readonly RunEnds _runEnds;
    private readonly PlanRunContexts _contexts;
    private readonly StepBaselines _baselines;

    /// <summary>
    /// The runner. Each setting of <paramref name="setup"/> that is not given is the record's default: the runner's own settings,
    /// no optional collaborators, the real delays and the system clock.
    /// </summary>
    public PlanRunner(FleetPlanStore store, PlanTools tools, IStepAgent agent, ILogger logger, PlanRunnerSetup? setup = null)
        : this(PlanRunnerParts.Create(new PlanRunnerCore(store, tools, agent, logger,
            setup?.Options ?? new PlanRunnerOptions(), setup?.Services ?? new PlanRunnerServices(), setup?.Clock ?? new PlanRunnerClock())))
    {
    }

    private PlanRunner(PlanRunnerParts parts)
    {
        _store = parts.Store;
        _logger = parts.Logger;
        _clock = parts.Clock;
        _services = parts.Services;
        _changedFiles = parts.ChangedFiles;
        _recovery = parts.Recovery;
        _lifecycle = parts.Lifecycle;
        _stepRunner = parts.StepRunner;
        _healer = parts.Healer;
        _parking = parts.Parking;
        _parallel = parts.Parallel;
        _runEnds = parts.RunEnds;
        _contexts = parts.Contexts;
        _baselines = parts.Baselines;
    }

    /// <summary>The parallel-group runner, which the tests run a group through directly.</summary>
    internal ParallelGroupRunner ParallelGroups => _parallel;

    /// <summary>Queues an approved plan to run after the plans already waiting.</summary>
    public void Enqueue(string planId) => _queue.Enqueue(planId);

    /// <summary>
    /// Starts the worker and picks up anything in flight: a plan approved or running when the backend last stopped (a reboot
    /// overnight, say) carries on instead of being forgotten.
    /// </summary>
    public void Start(CancellationToken stopping)
    {
        _baselines.Sweep(_store.Get);
        EnqueueInFlightPlans();
        _ = Task.Run(() => WorkQueueAsync(stopping));
    }

    /// <summary>Cancels a run in progress, or blocks a plan that is queued but not started. Returns false when there is nothing to stop.</summary>
    public bool Stop(string planId)
    {
        if (_queue.TryCancelActive(planId))
        {
            return true;
        }

        PlanRecord? plan = _store.Get(planId);
        if (plan is null || plan.Status is not (PlanStatus.Approved or PlanStatus.Running))
        {
            return false;
        }

        // Queued but not started: blocking it is enough, RunPlanAsync skips a plan that is not approved.
        _store.Update(planId, PlanRunTransitions.BlockPlan);
        return true;
    }

    /// <summary>True while the runner holds the plan: a run for it is in progress here.</summary>
    public bool IsRunning(string planId) => _queue.IsActive(planId);

    /// <summary>
    /// The user's call on a stopped or blocked plan (see <see cref="FleetPlanStore.SkipStep"/>). The skip is written into the
    /// plan's record too, so the next step's handoff says the step was skipped and its check never ran.
    /// </summary>
    public PlanRecord? SkipStep(string planId, int stepId)
    {
        PlanRecord? before = _store.Get(planId);
        PlanRecord? after = _store.SkipStep(planId, stepId);
        PlanStep? step = after?.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
        bool skipped = before?.Steps.FirstOrDefault(candidate => candidate.Id == stepId)?.Status != StepStatus.Done && step?.Status == StepStatus.Done;
        if (skipped)
        {
            _baselines.Forget(planId, stepId);
        }

        if (skipped && after is not null && step is not null)
        {
            _contexts.StepSkipped(planId, after, step);
        }

        return after;
    }

    /// <summary>
    /// Runs one queued plan: claims it, takes its run lease and keeps the machine awake while it runs, then records a user stop
    /// or the end of the run and releases the claim.
    /// </summary>
    internal async Task RunPlanAsync(string planId, CancellationToken stopping)
    {
        PlanRecord? plan = _store.Get(planId);
        if (plan is null || plan.Status is not (PlanStatus.Approved or PlanStatus.Running))
        {
            return;
        }

        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        if (!_queue.TryClaim(planId, runCancellation)) return;
        RunClaimed?.Invoke(planId);
        using FileStream? runLease = _store.TryAcquireRunLease(planId);
        if (runLease is null)
        {
            _store.AddEvent(planId,
                RunEvents.ForPlan(RunEventKind.RunLeaseBusy, "No run lease was available (another backend may own it, or this backend may lack access). This instance did not start duplicate work."));
            _queue.Release(planId);
            return;
        }

        _services.CancelFitProbes?.Invoke("Stopped: a plan needed this machine. Nothing changed.");

        // A plan left running overnight must not be stopped by the computer going to sleep.
        using IDisposable awake = _services.SleepGuard.Hold($"Agent Fleet is running the plan \"{plan.Title}\"");
        // Every command the run starts on the hub gets a temp folder of its own, so a test that deletes its temp folder cannot
        // delete the machine's. Worker commands get theirs from the worker session. Folders earlier runs could not remove go first.
        CommandTempFolders.SweepStale(CommandTempFolders.StaleAge);
        using IDisposable commandTemp = CommandTempFolders.ForRun();

        try
        {
            await ExecuteRunAsync(planId, runCancellation);
        }
        catch (OperationCanceledException) when (_queue.TakeUserStop(planId))
        {
            await _runEnds.RecordUserStopAsync(planId);
        }
        finally
        {
            _runEnds.TidyFinishedRun(planId);
            _queue.Release(planId);
            _contexts.Forget(planId);
        }
    }

    // Starts the plans that were approved or running when the backend last stopped, so they carry on after a restart.
    private void EnqueueInFlightPlans()
    {
        foreach (PlanSummary summary in _store.List())
        {
            if (summary.Status is PlanStatus.Approved or PlanStatus.Running)
            {
                _logger.LogInformation("Resuming plan {PlanId} ({Title}) after a restart.", summary.Id, summary.Title);
                _queue.Enqueue(summary.Id);
            }
        }
    }

    // Runs the queued plans one at a time until shutdown. A failure in one plan is that plan's alone: the queue goes on.
    private async Task WorkQueueAsync(CancellationToken stopping)
    {
        try
        {
            await foreach (string planId in _queue.ReadAll(stopping))
            {
                try
                {
                    await RunPlanAsync(planId, stopping);
                }
                // Only a shutdown ends the queue: a cancellation from anywhere else is this one plan's failure.
                catch (Exception exception) when (exception is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    _logger.LogError(exception, "Plan {PlanId} stopped unexpectedly.", planId);
                    // A failure before the run's own clean-up would otherwise leave the plan marked as running here.
                    _queue.Release(planId);
                    await _runEnds.RecordUnexpectedStopAsync(planId, exception);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down: a running plan stays "running" and resumes on the next start.
        }
    }

    // One pass over a claimed plan: its run deadline, recovery from a restart, the start events, the steps, and the end events.
    private async Task ExecuteRunAsync(string planId, CancellationTokenSource runCancellation)
    {
        PlanLimits limits = _lifecycle.ReadLimits();
        PlanRecord plan = _store.Update(planId, current => current.RunDeadlineUtc is null
            ? current with { RunDeadlineUtc = _clock.UtcNow() + limits.RunDuration }
            : current)!;

        if (await _recovery.RecoverAsync(planId, plan, runCancellation.Token) is not { } recovered)
        {
            return;
        }

        // A Junie Local model that unloaded itself while idle is loaded again now, as the run starts, so the first step does not wait for it.
        EngineWarmup.Start(_services, recovered, _logger, runCancellation.Token);
        _lifecycle.BeginRun(planId, recovered);

        // The plan is a graph, not a queue: the next step is the first one whose dependencies are done. A step that gets
        // stuck is parked, and only the steps that depend on it wait; everything else goes on.
        if (!await RunReadyStepsAsync(planId, runCancellation))
        {
            return;
        }

        _lifecycle.ReportRunEnd(planId);
        await _changedFiles.RecordAsync(planId);
    }

    // Runs the ready steps until none is left or the run has to end here. Returns false when the run must end (a step blocked
    // the plan, or the run deadline has passed) and true when nothing is left to run.
    private async Task<bool> RunReadyStepsAsync(string planId, CancellationTokenSource runCancellation)
    {
        while (true)
        {
            runCancellation.Token.ThrowIfCancellationRequested();
            PlanRecord current = _store.Get(planId)!;
            List<PlanStep> ready = [.. current.Steps.Where(candidate => candidate.Status == StepStatus.Pending && PlanGraph.IsReady(current, candidate))];
            if (ready.Count == 0)
            {
                if (_lifecycle.CloseRunIfNothingReady(planId)) return true;
                continue;
            }

            PlanStep step = ready[0];
            if (current.RunDeadlineUtc is { } runDeadline && _clock.UtcNow() >= runDeadline)
            {
                _parking.BlockForDeadline(current, step, step.Attempts + 1, deferPlanBlock: false);
                await _changedFiles.RecordAsync(planId);
                return false;
            }

            (ParallelGroupRunner.ParallelTurn turn, step) = await _parallel.TryRunAsync(planId, current, step, ready, runCancellation.Token);
            if (turn == ParallelGroupRunner.ParallelTurn.PickAgain) continue;
            if (turn == ParallelGroupRunner.ParallelTurn.EndRun) return false;
            if (!await RunOneStepAsync(planId, step, runCancellation.Token)) return false;
        }
    }

    // Runs one step on its own, after its preflight checks. Returns false when the step blocked the plan, which ends the run.
    private async Task<bool> RunOneStepAsync(string planId, PlanStep step, CancellationToken cancellationToken)
    {
        await _healer.PreflightChecksAsync(planId, [step.Id], cancellationToken);
        PlanRecord current = _store.Get(planId)!;
        step = current.Steps.First(candidate => candidate.Id == step.Id);
        if (step.Status != StepStatus.Pending)
        {
            return true;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // A step the user retried while the run went on starts from what the log says went wrong, as one retried at approval does.
        if (await _stepRunner.RunAsync(current, step, cancellationToken,
                new StepStart(FirstAttempt: step.Attempts + 1, PreviousFailure: LastStepFailures.Read(current).GetValueOrDefault(step.Id))) ||
            _store.Get(planId)!.Status != PlanStatus.Blocked)
        {
            return true;
        }

        await _changedFiles.RecordAsync(planId);
        return false;
    }
}
