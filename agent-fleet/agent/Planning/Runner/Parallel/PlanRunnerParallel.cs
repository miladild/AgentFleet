namespace AgentFleet;

// Steps of one parallel group: whether they can run side by side, and running them.
internal sealed partial class PlanRunner
{
    // The morning question is "what did it change?". When the project is a git repository, the run
    // log ends with git's own list of changed files. Best effort: never lets a failure here hide how
    // the run ended.
    private static int ParallelGroupEnd(IReadOnlyList<PlanStep> steps, int start)
    {
        string? group = steps[start].ParallelGroup;
        if (group is null)
        {
            return start + 1;
        }

        int end = start + 1;
        while (end < steps.Count && steps[end].ParallelGroup == group)
        {
            end++;
        }

        return end;
    }

    private async Task<string?> ParallelFallbackReasonAsync(PlanRecord plan, IReadOnlyList<PlanStep> steps, CancellationToken cancellationToken)
    {
        if (steps.Any(_options.IsTestsStep)) return "tests steps need an isolated step-start change baseline";
        if (_services.Workers is not null)
        {
            return "worker workspaces sync each completed step to the shared project before the next one starts";
        }

        if (_services.Fleet is null || _services.Health is null)
        {
            return "fleet routing health is unavailable";
        }

        if (steps.Select(step => step.Tier).Distinct(StringComparer.Ordinal).Count() != steps.Count)
        {
            return "the steps do not use distinct model tiers";
        }

        string? fileReason = ParallelFileOverlapReason(plan, steps);
        if (fileReason is not null)
        {
            return fileReason;
        }

        foreach (string tier in steps.Select(step => step.Tier).Distinct(StringComparer.Ordinal))
        {
            FleetNodeDefinition[] candidates = _services.Fleet.Nodes
                .Where(node => !node.Vision && node.Tier == tier)
                .ToArray();
            if (candidates.Length == 0)
            {
                return $"tier '{tier}' has no configured node";
            }

            bool ready = await WaitOutShortRestAsync(
                forceProbe => Task.WhenAll(candidates.Select(node => _services.Health.GetNodeAsync(node.Name, cancellationToken, forceProbe))),
                ShortRestWait,
                TimeSpan.FromSeconds(5),
                cancellationToken);
            if (!ready)
            {
                return $"no node in tier '{tier}' is ready";
            }
        }

        return null;
    }

    /// <summary>
    /// A machine that fails one request rests for a minute (see ResilientChatClient). Measured: a worker dropped one
    /// request as step 1 ended, and the group of three that started 18 s later ran one step at a time for its whole
    /// length. So a tier that is out only for that short rest is waited for before the group gives up on running in
    /// parallel; a machine that is slow or unreachable is not.
    /// </summary>
    internal static readonly TimeSpan ShortRestWait = TimeSpan.FromSeconds(75);

    internal static async Task<bool> WaitOutShortRestAsync(
        Func<bool, Task<NodeHealthSnapshot[]>> check,
        TimeSpan wait,
        TimeSpan poll,
        CancellationToken cancellationToken)
    {
        DateTimeOffset giveUp = DateTimeOffset.UtcNow + wait;
        for (bool again = false; ; again = true)
        {
            NodeHealthSnapshot[] health = await check(again);
            if (health.Any(snapshot => snapshot.Ready))
            {
                return true;
            }

            if (!health.Any(snapshot => snapshot.Failure == "request_failed") || DateTimeOffset.UtcNow >= giveUp)
            {
                return false;
            }

            await Task.Delay(poll, cancellationToken);
        }
    }

    private static string? ParallelFileOverlapReason(PlanRecord plan, IReadOnlyList<PlanStep> steps)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            return "the project folder is unavailable";
        }

        string root;
        try
        {
            root = Path.GetFullPath(plan.WorkingDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return "the project folder path is invalid";
        }

        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var filesUsedByEarlierSteps = new HashSet<string>(comparer);

        foreach (PlanStep step in steps)
        {
            if (step.Files.Count == 0)
            {
                return $"step {step.Id} does not name files, so independence cannot be checked";
            }

            var stepFiles = new HashSet<string>(comparer);
            foreach (string requestedPath in step.Files)
            {
                string path;
                try
                {
                    if (string.IsNullOrWhiteSpace(requestedPath) || requestedPath.IndexOfAny(['\0', '\r', '\n']) >= 0)
                    {
                        return $"step {step.Id} has an invalid file path";
                    }

                    path = Path.GetFullPath(Path.IsPathFullyQualified(requestedPath)
                        ? requestedPath
                        : Path.Combine(root, requestedPath));
                }
                catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
                {
                    return $"step {step.Id} has an invalid file path";
                }

                // A whole folder could hold the other steps' files, so it cannot be shown to be separate from them.
                if (Directory.Exists(path) || Path.EndsInDirectorySeparator(requestedPath))
                {
                    return $"step {step.Id} names a whole folder";
                }

                if (!path.StartsWith(rootPrefix, comparison) || LinkedPaths.HasLinkedPathComponent(root, path))
                {
                    return $"step {step.Id} names a path outside the project or through a link";
                }

                stepFiles.Add(path);
            }

            if (stepFiles.Overlaps(filesUsedByEarlierSteps))
            {
                return "two steps name the same file";
            }

            filesUsedByEarlierSteps.UnionWith(stepFiles);
        }

        return null;
    }

    private async Task<bool> RunParallelGroupAsync(PlanRecord plan, IReadOnlyList<PlanStep> steps, CancellationToken cancellationToken)
    {
        // Only the first model attempt runs concurrently. The runner waits for every edit to finish,
        // then verifies each step in order. Any retries run sequentially, and project-wide checks
        // cannot race ongoing edits.
        // An attempt that throws outside its own handling does not cost the others their results: they are still checked
        // and recorded, and only then is the exception raised again.
        // Each first attempt holds a worker session (see ModelAttemptResult.Workspace). A session is disposed once its
        // attempt has been handled, and any session still held when the group ends early (an exception or a cancellation)
        // is disposed in the finally. A retry stages a session of its own, so it never receives one of these.
        Exception? escaped = null;
        var firstAttempts = new ModelAttemptResult?[steps.Count];
        var retry = new List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)>();
        var failedSteps = new List<PlanStep>();
        var entered = new List<PlanStep>();
        try
        {
            // Every step of the group takes or keeps its starting state, one after another, before any first attempt writes into the project.
            foreach (PlanStep groupStep in steps)
            {
                await EnterStepAsync(plan, groupStep, 1, cancellationToken);
                entered.Add(groupStep);
            }

            // What went wrong with each step is read once, from the run log as it stands when the group starts.
            Dictionary<int, string> lastFailures = LastFailures(_store.Get(plan.Id)!);
            await Task.WhenAll(steps.Select(async (step, index) =>
            {
                try
                {
                    firstAttempts[index] = await RunModelAttemptAsync(plan, step, 1, lastFailures.GetValueOrDefault(step.Id), step.Tier, parallelGroup: true, cancellationToken: cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Interlocked.CompareExchange(ref escaped, exception, null);
                }
            }));

            foreach (int index in Enumerable.Range(0, steps.Count).OrderBy(i => steps[i].Id))
            {
                ModelAttemptResult? attempt = firstAttempts[index];
                if (attempt is null)
                {
                    continue;
                }

                PlanStep step = steps[index];
                try
                {
                    if (!attempt.ShouldVerify)
                    {
                        await RecoverFailedFirstAttemptAsync(plan, step, attempt, retry, failedSteps, cancellationToken);
                    }
                    else
                    {
                        await VerifyFirstAttemptAsync(plan, step, attempt, retry, failedSteps, cancellationToken);
                    }
                }
                finally
                {
                    attempt.Workspace?.Dispose();
                    firstAttempts[index] = null;
                }
            }

            // No retry is started after an unexpected failure. The step whose attempt threw is still running, and the plan queue
            // marks it failed as it does for any other unexpected stop.
            if (escaped is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(escaped);
            }
        }
        finally
        {
            // Attempts whose results were never handled (the group ended first) still hold their sessions.
            foreach (ModelAttemptResult? attempt in firstAttempts)
            {
                attempt?.Workspace?.Dispose();
            }

            // The steps are marked as stopped once their first attempts are handled, so a retry compares with that state. Only the
            // steps that were entered: a step the group did not reach keeps the mark it already had.
            foreach (PlanStep groupStep in entered)
            {
                LeaveStep(plan.Id, groupStep.Id);
            }
        }

        await RunParallelRetriesAsync(plan, retry, failedSteps, cancellationToken);
        return FinishParallelGroup(plan, failedSteps);
    }

    // A first attempt that produced no work to check: classify the failure, then either park the step, wait for
    // a machine to recover, or queue the step for a retry.
    private async Task RecoverFailedFirstAttemptAsync(PlanRecord plan, PlanStep step, ModelAttemptResult attempt,
        List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)> retry,
        List<PlanStep> failedSteps, CancellationToken cancellationToken)
    {
        FailureClass failureClass = (await RecordRoundClassifiedAsync(plan, step, 1, attempt, attempt.Failure ?? string.Empty,
            passed: false, (await _tools.ChangedFilesSinceAsync(plan, attempt.WorkBefore, cancellationToken)).Files, RepairLadder.RequestedTierRung)).Class;
        if (attempt.WorkspaceFailure is { } workspaceFailure)
        {
            await RecoverWorkspaceStagingFailureAsync(plan, step, attempt, workspaceFailure, retry, failedSteps, cancellationToken);
            return;
        }

        if (failureClass == FailureClass.Environment)
        {
            _parking.ParkForEnvironment(plan, step, 1, step.Tier, attempt.ModelNode, attempt.Failure ?? "The model route failed with an environment error.",
                "the selected model machine has a permission, security, or runtime problem");
            failedSteps.Add(step);
            return;
        }

        await RetryFailedModelCallAsync(plan, step, attempt, failureClass, retry, failedSteps, cancellationToken);
    }

    // The worker could not stage the step's workspace, so no model tools or edits ran. Move the step to another
    // worker when one is available, or wait out the failure and try the same worker again.
    private async Task RecoverWorkspaceStagingFailureAsync(PlanRecord plan, PlanStep step, ModelAttemptResult attempt, string workspaceFailure,
        List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)> retry,
        List<PlanStep> failedSteps, CancellationToken cancellationToken)
    {
        if (!attempt.ReroutableWorkspaceFailure)
        {
            _parking.ParkForEnvironment(plan, step, 1, step.Tier, attempt.Machine, workspaceFailure,
                "the selected worker workspace is not configured or could not be staged");
            failedSteps.Add(step);
            return;
        }

        _store.Update(plan.Id, current => current.WithStep(step.Id,
            currentStep => currentStep with { Attempts = Math.Min(currentStep.Attempts, 0) }));
        (string? alternate, string routeDetail) = await SelectRetryMachineAsync(plan, step, step.Tier, cancellationToken);
        if (alternate is not null)
        {
            if (step.Machine is not null)
            {
                step = step with { Machine = alternate };
                _store.Update(plan.Id, current => current.WithStep(step.Id,
                    currentStep => currentStep with { Machine = alternate }));
            }
            _store.AddEvent(plan.Id, step.Id, 1, RunEventKind.RecoveryRouted, step.Tier,
                detail: $"Worker staging failed before model tools or edits. {routeDetail}", workspaceNode: alternate);
            retry.Add((step.Id, workspaceFailure, 1, null, alternate, attempt.Session));
        }
        else
        {
            int waitNumber = CountWaitingEvents(plan.Id, step.Id) + 1;
            TimeSpan delay = DelayWithinRunDeadline(plan, _clock.TransientDelay(waitNumber - 1));
            _store.AddEvent(plan.Id, step.Id, 1, RunEventKind.Waiting, step.Tier, node: attempt.Machine,
                detail: $"Worker staging failed before model tools or edits ({RunText.Summarize(workspaceFailure)}). Waiting {Duration(delay)} (wait {waitNumber}) before retrying; this does not count as an attempt.",
                workspaceNode: attempt.Machine);
            await DelayBeforeRetryAsync(delay, cancellationToken);
            retry.Add((step.Id, workspaceFailure, 1, null, null, attempt.Session));
        }
    }

    // The model call failed before it produced a result. Infrastructure and unknown failures do not spend an attempt:
    // the step waits (or is moved to another model machine) and the attempt count is reset.
    private async Task RetryFailedModelCallAsync(PlanRecord plan, PlanStep step, ModelAttemptResult attempt, FailureClass failureClass,
        List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)> retry,
        List<PlanStep> failedSteps, CancellationToken cancellationToken)
    {
        bool noAttemptSpent = failureClass is FailureClass.Infra or FailureClass.Unknown;
        string? modelOverride = null;
        if (noAttemptSpent)
        {
            _store.Update(plan.Id, current => current.WithStep(step.Id,
                currentStep => currentStep with { Attempts = Math.Min(currentStep.Attempts, 0) }));
            if (failureClass == FailureClass.Unknown)
            {
                int unknownFailures = CountClassifiedRounds(plan.Id, step.Id, FailureClass.Unknown);
                if (unknownFailures >= 5)
                {
                    _parking.ParkForUnknown(plan, step, 1, attempt.FailureException, attempt.Failure);
                    failedSteps.Add(step);
                    return;
                }

                TimeSpan delay = DelayWithinRunDeadline(plan, TimeSpan.FromSeconds(20 * unknownFailures));
                _store.AddEvent(plan.Id, step.Id, 1, RunEventKind.Waiting, step.Tier, node: attempt.ModelNode,
                    detail: $"Unknown failure on {attempt.ModelNode ?? "the selected model machine"}: {RunText.Summarize(attempt.Failure ?? "unknown failure")}. Waiting at least {Duration(delay)} (unknown failure {unknownFailures} of 5) before retrying; this does not count as an attempt.",
                    modelNode: attempt.ModelNode, workspaceNode: attempt.Machine);
                await DelayBeforeRetryAsync(delay, cancellationToken);
            }
            else
            {
                bool workerTransportFailure = IsWorkerTransportFailure(attempt.FailureException);
                modelOverride = workerTransportFailure
                    ? null
                    : await RouteFailedModelAsync(plan, step, step.Tier, attempt.ModelNode,
                        attempt.Machine, 1, cancellationToken);
                if (modelOverride is null)
                {
                    (modelOverride, _) = await WaitForInfrastructureRecoveryAsync(plan, step, step.Tier,
                        attempt.ModelNode, attempt.Machine, 1, attempt.Failure,
                        CountWaitingEvents(plan.Id, step.Id), cancellationToken, allowRoute: !workerTransportFailure);
                }
            }
        }
        retry.Add((step.Id, attempt.Failure ?? "The model call did not complete.", noAttemptSpent ? 1 : 2, modelOverride, null, attempt.Session));
    }

    // The first attempt produced work: run the step's check. A passing check completes the step. A failing check is
    // queued for a retry in the same conversation, unless the failure is an environment problem that parks the step.
    private async Task VerifyFirstAttemptAsync(PlanRecord plan, PlanStep step, ModelAttemptResult attempt,
        List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)> retry,
        List<PlanStep> failedSteps, CancellationToken cancellationToken)
    {
        StepCompletion check = await _tools.TryCompleteStepAsync(
            plan.Id, step.Id, RunText.Summarize(attempt.Summary), cancellationToken, FilesToCreate(plan, step));
        long? verification = RecordCheck(plan, step, 1, check, RunText.ViaNode(attempt.Summary));
        await RecordRoundClassifiedAsync(plan, step, 1, attempt, check.Output ?? check.Message, check.Done,
            (await _tools.ChangedFilesSinceAsync(plan, attempt.WorkBefore, cancellationToken)).Files, RepairLadder.RequestedTierRung, round: 1);
        if (check.Done)
        {
            _store.AddEvent(plan.Id, step.Id, 1, RunEventKind.CheckPassed, step.Tier,
                detail: step.Verify is null ? "No automatic check for this step." : $"`{step.Verify}` passed.");
            _store.AddEvent(plan.Id, step.Id, 1, RunEventKind.StepDone, step.Tier,
                detail: StepDoneDetail(plan, step, 1, check.Restored, allowReview: false));
            RecordStepDone(plan, step, verification, RunText.ViaNode(attempt.Summary));
            // After the step-done note: the note reads the stray files from the starting state.
            _baselines.Forget(plan.Id, step.Id);
            return;
        }

        string failure = WithStrayNote(plan, step, check.Output ?? check.Message);
        if (EnvironmentProblems.BlockReason(failure) is { } environmentReason)
        {
            _parking.ParkForEnvironment(plan, step, 1, step.Tier, RunText.ViaNode(attempt.Summary), failure, environmentReason);
            failedSteps.Add(step);
        }
        else
        {
            _store.AddEvent(plan.Id, step.Id, 1, RunEventKind.CheckFailed, step.Tier, detail: failure,
                rung: RepairLadder.RequestedTierRung, round: 1);
            // The conversation that made the first attempt carries on: it is told what the check said.
            retry.Add((step.Id, failure, attempt.Session is { HasHistory: true } ? 1 : 2, null, null, attempt.Session));
        }
    }

    // Queued steps run one at a time, in step order, each from the current plan record.
    private async Task RunParallelRetriesAsync(PlanRecord plan,
        List<(int StepId, string Failure, int FirstAttempt, string? ModelOverride, string? WorkspaceOverride, IStepSession? Session)> retry,
        List<PlanStep> failedSteps, CancellationToken cancellationToken)
    {
        foreach ((int stepId, string failure, int firstAttempt, string? modelOverride, string? workspaceOverride, IStepSession? session) in retry.OrderBy(item => item.StepId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlanRecord current = _store.Get(plan.Id)!;
            PlanStep step = current.Steps.Single(candidate => candidate.Id == stepId);
            if (!await RunStepAsync(current, step, cancellationToken, firstAttempt,
                previousFailure: failure, deferPlanBlock: true, initialModelOverride: modelOverride,
                initialWorkspaceOverride: workspaceOverride, continuingSession: session))
            {
                failedSteps.Add(step);
            }
        }
    }

    // A parked step is not the end of the plan: the rest goes on. Only a harder stop (the run deadline) ends it here.
    private bool FinishParallelGroup(PlanRecord plan, List<PlanStep> failedSteps)
    {
        PlanRecord afterGroup = _store.Get(plan.Id)!;
        PlanStep[] hardStops = failedSteps
            .Select(failed => afterGroup.Steps.First(step => step.Id == failed.Id))
            .Where(failed => failed.Status == StepStatus.Failed)
            .ToArray();
        if (hardStops.Length == 0)
        {
            return true;
        }

        _store.Update(plan.Id, current => current with { Status = PlanStatus.Blocked });
        foreach (PlanStep failed in hardStops)
        {
            _parking.AddBlockedEvent(plan.Id, failed, failed.Note);
        }

        return false;
    }

    private enum ParallelTurn
    {
        RunOneStep,
        PickAgain,
        EndRun
    }

    /// <summary>
    /// Runs the ready steps of the next step's parallel group side by side, when they can. Otherwise the result is
    /// RunOneStep with the step to run on its own.
    /// </summary>
    private async Task<(ParallelTurn Turn, PlanStep Step)> TryRunParallelGroupAsync(string planId, PlanRecord current, PlanStep step,
        List<PlanStep> ready, CancellationToken cancellationToken)
    {
        int position = current.Steps.ToList().FindIndex(candidate => candidate.Id == step.Id);
        if (step.ParallelGroup is not null)
        {
            int groupEnd = ParallelGroupEnd(current.Steps, position);
            List<PlanStep> group = current.Steps
                .Skip(position)
                .Take(groupEnd - position)
                .Where(candidate => ready.Any(waiting => waiting.Id == candidate.Id))
                .ToList();
            if (group.Count > 1)
            {
                await PreflightChecksAsync(planId, group.Select(candidate => candidate.Id).ToList(), cancellationToken);
                current = _store.Get(planId)!;
                group = group
                    .Select(member => current.Steps.First(candidate => candidate.Id == member.Id))
                    .Where(member => member.Status == StepStatus.Pending)
                    .ToList();
                if (group.Count == 0)
                {
                    return (ParallelTurn.PickAgain, step);
                }

                if (group.Count > 1)
                {
                    string? fallbackReason = await ParallelFallbackReasonAsync(current, group, cancellationToken);
                    if (fallbackReason is null)
                    {
                        _store.AddEvent(planId, null, null, RunEventKind.ParallelStarted,
                            detail: $"Steps {string.Join(", ", group.Select(candidate => candidate.Id))} are starting concurrently on distinct ready tiers.");
                        if (!await RunParallelGroupAsync(current, group, cancellationToken))
                        {
                            await RecordChangedFilesAsync(planId);
                            return (ParallelTurn.EndRun, step);
                        }

                        return (ParallelTurn.PickAgain, step);
                    }

                    bool firstInGroup = position == 0 || current.Steps[position - 1].ParallelGroup != step.ParallelGroup;
                    if (firstInGroup)
                    {
                        _store.AddEvent(planId, null, null, RunEventKind.ParallelFallback,
                            detail: $"Parallel group '{step.ParallelGroup}' will run in order because {fallbackReason}.");
                    }
                }

                step = group[0];
            }
        }

        return (ParallelTurn.RunOneStep, step);
    }
}
