using System.Text;

namespace AgentFleet;

/// <summary>Marks a step done once its check passes, commits its work, and records a step as failed.</summary>
internal sealed class PlanStepCompletion
{
    private readonly IPlanRunStore _store;
    private readonly PlanGitRepository _git;
    private readonly PlanStepRunner _runner;

    /// <summary>Creates the completion over the plan store, the git queries and the step runner.</summary>
    public PlanStepCompletion(IPlanRunStore store, PlanGitRepository git, PlanStepRunner runner)
    {
        _store = store;
        _git = git;
        _runner = runner;
    }

    /// <summary>The outcome of a step's check: whether it passed, the output to show, the exit code, and the note about files the fleet put back, and the tests a failed check named.</summary>
    private sealed record StepCheckResult(bool Passed, string? Output, int? ExitCode, string? RestoredNote, TestRunNames? Tests);

    /// <summary>
    /// Runs the step's own verify command and only then marks it done. The command comes from the approved plan, never from
    /// whoever is asking, so a step cannot be waved through. The options' RequiredFiles are paths the step named that did not
    /// exist when it started. A check such as `node --test` passes with no tests at all, so a step that was meant to create a
    /// file cannot be waved through by a model that never created it: those files must exist afterwards.
    /// </summary>
    public async Task<StepCompletion> TryCompleteStepAsync(string planId, int stepId, string? note,
        CancellationToken cancellationToken, StepCompletionOptions? options = null)
    {
        options ??= new StepCompletionOptions();
        PlanRecord? plan = _store.Get(planId?.Trim() ?? string.Empty);
        if (plan is null)
        {
            return new StepCompletion(false, "Error: there is no plan with that id.");
        }

        string marker = PlanMarker.Marker(plan.Id);
        if (RefusalBeforeStart(plan, stepId, marker) is { } early)
        {
            return early;
        }

        plan = MarkRunning(plan.Id, stepId);
        PlanStep step = plan.Steps.First(candidate => candidate.Id == stepId);

        // Before the check (the model's own test runs may have deleted something the check needs) and after it.
        List<string> restored = [.. await _git.RestoreUnnamedDeletionsAsync(plan, cancellationToken)];
        if (PolicyRefusal(step) is { } blocked)
        {
            return blocked;
        }

        StepCheckResult check = await RunCheckAsync(plan, step, restored, options, cancellationToken);
        return FinishCheckedStep(plan, step, note, options, check);
    }

    // Marks the plan and the step as running. The step keeps the time of its first attempt.
    private PlanRecord MarkRunning(string planId, int stepId)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return _store.Update(planId, current => PlanRunTransitions.StartCheckedStep(current, stepId, now))!;
    }

    // The approved check must be one the unattended policy allows, whatever the model asks for. Null when it is allowed.
    private static StepCompletion? PolicyRefusal(PlanStep step)
    {
        if (step.Verify is null || PlanRunnerToolPolicy.CommandRefusal(step.Verify) is not { } refusal)
        {
            return null;
        }

        string blocked = $"Blocked by unattended plan policy: the approved check cannot run safely. {refusal}";
        return new StepCompletion(false, blocked, blocked);
    }

    // The refusals that come before anything changes: the plan exists and is approved or running, the step is in it,
    // the steps it depends on are done, and it is not done already (that one is a success). Null means go on.
    private static StepCompletion? RefusalBeforeStart(PlanRecord plan, int stepId, string marker)
    {
        if (plan.Status is not (PlanStatus.Approved or PlanStatus.Running))
        {
            return new StepCompletion(
                false,
                $"Error: plan is {plan.Status.Replace('-', ' ')}, so no step can be completed. {marker}\n" +
                "It needs the user's approval first. Do not change anything until it is approved.");
        }

        PlanStep? step = plan.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
        if (step is null)
        {
            return new StepCompletion(false, $"Error: the plan has no step {stepId}. {marker}");
        }

        PlanStep? earlier = PlanGraph.Unmet(plan, step).FirstOrDefault();
        if (earlier is not null)
        {
            return new StepCompletion(false, $"Error: step {earlier.Id} ({earlier.Title}) is not done yet, and this step depends on it. {marker}");
        }

        if (step.IsDone)
        {
            return new StepCompletion(true, $"Step {stepId} is already done. {marker}");
        }

        return null;
    }

    // Runs the check and adds the files the fleet put back during it to those put back before it.
    private async Task<StepCheckResult> RunCheckAsync(
        PlanRecord plan,
        PlanStep step,
        List<string> restored,
        StepCompletionOptions options,
        CancellationToken cancellationToken)
    {
        (bool passed, string? output, int? exitCode, TestRunNames? tests, List<string> restoredAfter) =
            await RunVerifyAsync(plan, step, options, cancellationToken);
        restored.AddRange(restoredAfter);

        string? restoredNote = RestoredNote(restored);
        if (restoredNote is not null && !passed)
        {
            output = $"{output}\n\n{restoredNote}";
        }

        return new StepCheckResult(passed, output, exitCode, restoredNote, tests);
    }

    // Runs the step's verify command when it has one. Returns whether it passed, the output to show, the exit code,
    // the tests a failed check named, and the files the fleet put back from git after the run. A step without a verify command passes unchecked.
    private async Task<(bool Passed, string? Output, int? ExitCode, TestRunNames? Tests, List<string> RestoredAfter)> RunVerifyAsync(
        PlanRecord plan,
        PlanStep step,
        StepCompletionOptions options,
        CancellationToken cancellationToken)
    {
        if (step.Verify is not { } verify)
        {
            return (true, null, null, null, new List<string>());
        }

        bool fullCheckOutput = options.FullCheckOutput;
        string result = await _runner.RunStepCheckAsync(plan, verify, cancellationToken, options.BoundedRunner);
        // A run whose tests finished with something still open is not a pass, whatever its result lines look like.
        string? openResource = OpenHandlePreload.ResourceFrom(result);
        bool passed = result.StartsWith("Exit code: 0", StringComparison.Ordinal) && openResource is null;
        int? exitCode = PlanCheckOutput.ExitCodeOf(result);
        string full = FailureLocation.ProjectRelative(result, plan.WorkingDirectory);
        string? output = fullCheckOutput ? full : PlanCheckOutput.Shorten(full);
        if (openResource is not null)
        {
            output = $"{output}\n\n{OpenHandlePreload.Explanation(openResource)}";
        }

        List<string> restoredAfter = [.. await _git.RestoreUnnamedDeletionsAsync(plan, cancellationToken)];
        return (passed, output, exitCode, passed ? null : TestRunNames.Read(full), restoredAfter);
    }

    private static string? RestoredNote(IReadOnlyList<string> restored) =>
        restored.Count == 0
            ? null
            : $"The fleet put back {string.Join(", ", restored.Distinct(StringComparer.OrdinalIgnoreCase))} from git: deleted while this " +
              "step ran, and no step of the plan names it. Tests and checks must not delete project files; a test that needs a " +
              "file of its own writes it under the system's temp folder.";

    // Decides the reply once the check has run: a missing file or a failed check is a refusal, a pass is committed
    // unless the caller defers the commit to the worker sync.
    private StepCompletion FinishCheckedStep(PlanRecord plan, PlanStep step, string? note, StepCompletionOptions options, StepCheckResult check)
    {
        string marker = PlanMarker.Marker(plan.Id);
        if (check.Passed && options.RequiredFiles is { Count: > 0 } required &&
            MissingFilesRefusal(plan, step.Id, step, required, marker) is { } missingFiles)
        {
            return missingFiles;
        }

        if (!check.Passed)
        {
            return VerifyFailure(plan, step, check);
        }

        if (options.DeferCommit)
        {
            return new StepCompletion(true, $"Step {step.Id} passed its approved check; waiting for the worker sync before marking it done.", check.Output, check.RestoredNote, check.ExitCode);
        }

        PlanRecord updated = CommitStepDone(plan.Id, step.Id, note);
        return new StepCompletion(true, DoneReply(step, updated, step.Id, marker), check.Output, check.RestoredNote, check.ExitCode);
    }

    // A passing check is not enough when the files the step was meant to create are still missing. Null when they all exist.
    private StepCompletion? MissingFilesRefusal(PlanRecord plan, int stepId, PlanStep step, IReadOnlyCollection<string> requiredFiles, string marker)
    {
        // A named folder ("test/") counts once it exists, a pattern ("test/*.test.ts") once a file matches it.
        string[] missing = [.. requiredFiles.Where(path => !FleetPlanContext.DeclaredExists(path))];
        if (missing.Length == 0)
        {
            return null;
        }

        string shown = string.Join(", ", missing.Select(path => PlanGitRepository.RelativeTo(plan.WorkingDirectory, path)));
        string message = $"The step's check passed, but the file(s) this step was meant to create still do not exist: {shown}.";
        _store.Update(plan.Id, current => PlanRunTransitions.FailStepMissingFiles(current, stepId, shown));
        return new StepCompletion(
            false,
            $"Step {stepId} is NOT done: {message} (attempt {step.Attempts}). {marker}\n\n" +
            "Create them with write_file (in the project folder) and try again. A passing check is not enough when the work was never done.",
            message);
    }

    private StepCompletion VerifyFailure(PlanRecord plan, PlanStep step, StepCheckResult check)
    {
        _store.Update(plan.Id, current => PlanRunTransitions.FailStepFailedCheck(current, step.Id));
        return new StepCompletion(
            false,
            $"Step {step.Id} is NOT done: its verify command `{step.Verify}` failed (attempt {step.Attempts}). {PlanMarker.Marker(plan.Id)}\n{check.Output}\n\n" +
            "Read the output, fix the cause, and try again. If you cannot fix it, say so instead of claiming it works.",
            check.Output, ExitCode: check.ExitCode, Tests: check.Tests);
    }

    private static string DoneReply(PlanStep step, PlanRecord updated, int stepId, string marker)
    {
        var reply = new StringBuilder();
        reply.AppendLine(step.Verify is null
            ? $"Step {stepId} marked done (it had no verify command, so nothing was checked). {marker}"
            : $"Step {stepId} verified and marked done. {marker}");
        PlanStep? next = updated.Steps.FirstOrDefault(candidate => !candidate.IsDone);
        reply.Append(next is null
            ? "All steps are done. Give the user a short summary of what changed."
            : $"Next: step {next.Id}, {next.Title}.");
        return reply.ToString();
    }

    /// <summary>Records a step as done in the store, with the note the model gave, and returns the plan as it is after the change.</summary>
    public PlanRecord CommitStepDone(string planId, int stepId, string? note)
    {
        return _store.Update(planId, current => PlanRunTransitions.CompleteStep(current, stepId, note, DateTimeOffset.UtcNow))!;
    }
}
