namespace AgentFleet;

/// <summary>
/// Runs a step's new tests against the code as it was before the step, to show that the tests catch the change.
/// </summary>
internal sealed partial class StepChecks
{
    /// <summary>Whether the step's new tests fail on the code as it was before the step; null when that is not asked.</summary>
    private async Task<FailFirstResult?> CheckFailFirstAsync(StepAttemptSite site, IWorkerWorkspaceSession workspace, bool isFinalValidation,
        StepCompletion result, CancellationToken cancellationToken)
    {
        if (!IsFailFirstAsked(site, isFinalValidation, result))
        {
            return null;
        }

        if (_baselines.WorkSnapshotAt(site.Plan, site.Step) is not { } stepStart)
        {
            return RecordFailFirst(site, new FailFirstResult("unavailable", [], null), withDuration: false);
        }

        FailFirstResult? failFirst = await JudgeNewTestsAsync(new FailFirstSubject(site, workspace, stepStart), isFinalValidation, result, cancellationToken);
        return failFirst is null ? null : RecordFailFirst(site, failFirst, withDuration: true);
    }

    private bool IsFailFirstAsked(StepAttemptSite site, bool isFinalValidation, StepCompletion result) =>
        !_options.IsTestFirstTestsStep(site.Step) && result.Done && !(isFinalValidation && site.Plan.Steps.Count > 1) &&
        _options.FailFirst != FailFirstMode.Off;

    private async Task<FailFirstResult?> JudgeNewTestsAsync(FailFirstSubject subject, bool isFinalValidation, StepCompletion result,
        CancellationToken cancellationToken)
    {
        (StepAttemptSite site, IWorkerWorkspaceSession workspace, WorkSnapshot stepStart) = subject;
        PlanRecord plan = site.Plan;
        // The round's work is in the hub's copy once it is synced, and the step-start snapshot is of the hub's copy. The worker scope
        // is still current here, and git in the worker's copy (no commit, its own paths) cannot describe the step's work.
        WorkChange current;
        using (WorkerWorkspaceContext.Suspend())
        {
            current = await _tools.Snapshots.ChangedFilesSinceAsync(plan, stepStart, cancellationToken);
        }

        string[] tests = [.. current.Files.Where(TestPaths.IsTestPath)];
        string[] code = [.. current.Files.Where(path => !TestPaths.IsTestPath(path))];
        if (tests.Length == 0)
        {
            return new FailFirstResult("no-test-changes", [], null);
        }

        if (code.Length == 0)
        {
            return new FailFirstResult("tests-only", tests, null);
        }

        if (_unverified.Reason(site, current.Files, isFinalValidation, result.Output ?? result.Message) is not null)
        {
            return null;
        }

        IReadOnlyDictionary<string, byte[]?>? overlay = FailFirst.CreateOverlay(stepStart, current.Files, plan.WorkingDirectory!,
            (head, relative) => FailFirst.ReadHead(plan.WorkingDirectory!, head, relative));
        if (overlay is null)
        {
            return new FailFirstResult("unavailable", tests, null);
        }

        return await RunNewTestsOnPriorCodeAsync(site, workspace, tests, overlay, cancellationToken);
    }

    private async Task<FailFirstResult> RunNewTestsOnPriorCodeAsync(StepAttemptSite site, IWorkerWorkspaceSession workspace, string[] tests,
        IReadOnlyDictionary<string, byte[]?> overlay, CancellationToken cancellationToken)
    {
        PlanRecord plan = site.Plan;
        PlanStep step = site.Step;
        ModelAttemptResult model = site.Model;
        try
        {
            FailFirstCheckResult scratch = await _services.Workers!.RunScratchCheckAsync(new ScratchCheckTarget(plan.Id, plan.WorkingDirectory, step.Id, model.Machine!), workspace,
                overlay, step.Verify ?? string.Empty, cancellationToken);
            return new FailFirstResult(ScratchOutcome(scratch), tests, scratch.ExitCode, scratch.DurationSeconds);
        }
        catch (WorkerCommandTimeoutException)
        {
            return new FailFirstResult("timed-out", tests, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new FailFirstResult("unavailable", tests, null);
        }
    }

    private static string ScratchOutcome(FailFirstCheckResult scratch)
    {
        if (scratch.TimedOut)
        {
            return "timed-out";
        }

        if (EnvironmentProblems.BlockReason(scratch.Output) is not null)
        {
            return "unavailable";
        }

        return scratch.ExitCode == 0 ? "passed-before" : "failed-before";
    }

    private FailFirstResult RecordFailFirst(StepAttemptSite site, FailFirstResult failFirst, bool withDuration)
    {
        PlanRunEvent failEvent = RunEvents.ForStep(site.Step.Id, site.Attempt, site.Tier, RunEventKind.FailFirst, FailFirst.Evidence(failFirst))
            with { Node = site.Model.Machine, ModelNode = site.Model.ModelNode, WorkspaceNode = site.Model.Machine };
        if (withDuration)
        {
            failEvent = failEvent with { DurationSeconds = (int)Math.Ceiling(failFirst.DurationSeconds) };
        }

        _store.AddEvent(site.Plan.Id, failEvent);
        return failFirst;
    }
}
