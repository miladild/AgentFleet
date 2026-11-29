namespace AgentFleet;

// Running a step's new tests against the code from before the step.
internal sealed partial class PlanRunner
{
    /// <summary>Whether the step's new tests fail on the code as it was before the step; null when that is not asked.</summary>
    private async Task<FailFirstResult?> CheckFailFirstAsync(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model,
        IWorkerWorkspaceSession workspace, bool isFinalValidation, StepCompletion result, CancellationToken cancellationToken)
    {
        FailFirstResult? failFirst = null;
        if (!IsTestsStep(step) && result.Done && !(isFinalValidation && plan.Steps.Count > 1) && _failFirstMode != FailFirstMode.Off &&
            _failFirstSnapshots.TryGetValue($"{plan.Id}:{step.Id}", out PlanTools.WorkSnapshot? stepStart))
        {
            WorkChange current = await ChangedFilesSinceAsync(plan, stepStart, cancellationToken);
            string[] tests = current.Files.Where(IsTestPath).ToArray();
            string[] code = current.Files.Where(path => !IsTestPath(path)).ToArray();
            if (tests.Length == 0)
                failFirst = new FailFirstResult("no-test-changes", [] , null);
            else if (code.Length == 0)
                failFirst = new FailFirstResult("tests-only", tests, null);
            else if (UnverifiedPassReason(plan, step, model, current.Files, isFinalValidation, result.Output ?? result.Message) is null)
            {
                IReadOnlyDictionary<string, byte[]?>? overlay = FailFirst.CreateOverlay(stepStart, current.Files, plan.WorkingDirectory!,
                    (head, relative) => FailFirst.ReadHead(plan.WorkingDirectory!, head, relative));
                if (overlay is null)
                    failFirst = new FailFirstResult("unavailable", tests, null);
                else
                {
                    try
                    {
                        FailFirstCheckResult scratch = await _workerWorkspaces!.RunScratchCheckAsync(plan, step, model.Machine!, workspace,
                            overlay, step.Verify ?? string.Empty, cancellationToken);
                        string output = scratch.Output;
                        string failOutcome = scratch.TimedOut ? "timed-out" : EnvironmentBlockReason(output) is not null ? "unavailable" : scratch.ExitCode == 0 ? "passed-before" : "failed-before";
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
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FailFirst, tier, model.Machine,
                    FailFirst.Evidence(failFirst), modelNode: model.ModelNode, workspaceNode: model.Machine,
                    durationSeconds: (int)Math.Ceiling(failFirst.DurationSeconds));
        }
        else if (!IsTestsStep(step) && result.Done && !(isFinalValidation && plan.Steps.Count > 1) && _failFirstMode != FailFirstMode.Off)
        {
            failFirst = new FailFirstResult("unavailable", [], null);
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FailFirst, tier, model.Machine,
                FailFirst.Evidence(failFirst), modelNode: model.ModelNode, workspaceNode: model.Machine);
        }

        return failFirst;
    }
}
