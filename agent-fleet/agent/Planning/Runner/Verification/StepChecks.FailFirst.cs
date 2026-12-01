namespace AgentFleet;

// Running a step's new tests against the code from before the step.
internal sealed partial class StepChecks
{
    /// <summary>Whether the step's new tests fail on the code as it was before the step; null when that is not asked.</summary>
    private async Task<FailFirstResult?> CheckFailFirstAsync(StepAttemptSite site, IWorkerWorkspaceSession workspace, bool isFinalValidation,
        StepCompletion result, CancellationToken cancellationToken)
    {
        PlanRecord plan = site.Plan;
        PlanStep step = site.Step;
        ModelAttemptResult model = site.Model;
        FailFirstResult? failFirst = null;
        if (!_options.IsTestFirstTestsStep(step) && result.Done && !(isFinalValidation && plan.Steps.Count > 1) && _options.FailFirst != FailFirstMode.Off &&
            _baselines.WorkSnapshotAt(plan, step) is { } stepStart)
        {
            WorkChange current = await _tools.ChangedFilesSinceAsync(plan, stepStart, cancellationToken);
            string[] tests = current.Files.Where(TestPaths.IsTestPath).ToArray();
            string[] code = current.Files.Where(path => !TestPaths.IsTestPath(path)).ToArray();
            if (tests.Length == 0)
                failFirst = new FailFirstResult("no-test-changes", [] , null);
            else if (code.Length == 0)
                failFirst = new FailFirstResult("tests-only", tests, null);
            else if (_unverified.Reason(site, current.Files, isFinalValidation, result.Output ?? result.Message) is null)
            {
                IReadOnlyDictionary<string, byte[]?>? overlay = FailFirst.CreateOverlay(stepStart, current.Files, plan.WorkingDirectory!,
                    (head, relative) => FailFirst.ReadHead(plan.WorkingDirectory!, head, relative));
                if (overlay is null)
                    failFirst = new FailFirstResult("unavailable", tests, null);
                else
                {
                    try
                    {
                        FailFirstCheckResult scratch = await _services.Workers!.RunScratchCheckAsync(plan, step, model.Machine!, workspace,
                            overlay, step.Verify ?? string.Empty, cancellationToken);
                        string output = scratch.Output;
                        string failOutcome = scratch.TimedOut ? "timed-out" : EnvironmentProblems.BlockReason(output) is not null ? "unavailable" : scratch.ExitCode == 0 ? "passed-before" : "failed-before";
                        failFirst = new FailFirstResult(failOutcome, tests, scratch.ExitCode, scratch.DurationSeconds);
                    }
                    catch (WorkerCommandTimeoutException)
                    {
                        failFirst = new FailFirstResult("timed-out", tests, null);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failFirst = new FailFirstResult("unavailable", tests, null);
                    }
                }
            }
            if (failFirst is not null)
                _store.AddEvent(plan.Id,
                    RunEvents.ForStep(step.Id, site.Attempt, site.Tier, RunEventKind.FailFirst, FailFirst.Evidence(failFirst))
                        with { Node = model.Machine, ModelNode = model.ModelNode, WorkspaceNode = model.Machine, DurationSeconds = (int)Math.Ceiling(failFirst.DurationSeconds) });
        }
        else if (!_options.IsTestFirstTestsStep(step) && result.Done && !(isFinalValidation && plan.Steps.Count > 1) && _options.FailFirst != FailFirstMode.Off)
        {
            failFirst = new FailFirstResult("unavailable", [], null);
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, site.Attempt, site.Tier, RunEventKind.FailFirst, FailFirst.Evidence(failFirst))
                    with { Node = model.Machine, ModelNode = model.ModelNode, WorkspaceNode = model.Machine });
        }

        return failFirst;
    }
}
