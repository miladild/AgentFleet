using System.Text;

namespace AgentFleet;

// Marking a step done once its check passes, committing its work, and recording a step as failed.
internal sealed partial class PlanTools
{
    public async Task<string> CompleteStepAsync(string planId, int stepId, string? note, CancellationToken cancellationToken) =>
        (await TryCompleteStepAsync(planId, stepId, note, cancellationToken)).Message;

    // Runs the step's own verify command and only then marks it done. The command comes from the
    // approved plan, never from whoever is asking, so a step cannot be waved through.
    //
    // requiredFiles: paths the step named that did not exist when it started. A check such as `node --test`
    // passes with no tests at all, so a step that was meant to create a file cannot be waved through by a
    // model that never created it: those files must exist afterwards.
    public async Task<StepCompletion> TryCompleteStepAsync(
        string planId,
        int stepId,
        string? note,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? requiredFiles = null,
        bool deferCommit = false,
        bool fullCheckOutput = false)
    {
        PlanRecord? plan = _store.Get(planId?.Trim() ?? string.Empty);
        if (plan is null)
        {
            return new StepCompletion(false, "Error: there is no plan with that id.");
        }

        string marker = FleetPlanStore.Marker(plan.Id);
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

        if (step.Status == StepStatus.Done)
        {
            return new StepCompletion(true, $"Step {stepId} is already done. {marker}");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        plan = _store.Update(plan.Id, current => WithStep(current, stepId, s => s with
        {
            Status = StepStatus.Running,
            StartedUtc = s.StartedUtc ?? now
        }) with { Status = PlanStatus.Running })!;
        step = plan.Steps.First(candidate => candidate.Id == stepId);

        // Before the check (the model's own test runs may have deleted something the check needs) and after it.
        List<string> restored = [.. await RestoreUnnamedDeletionsAsync(plan, cancellationToken)];
        bool passed = true;
        string? output = null;
        int? exitCode = null;
        if (step.Verify is not null)
        {
            if (PlanRunnerToolPolicy.CommandRefusal(step.Verify) is { } refusal)
            {
                string blocked = $"Blocked by unattended plan policy: the approved check cannot run safely. {refusal}";
                return new StepCompletion(false, blocked, blocked);
            }

            string result = await RunStepCheckAsync(plan, step.Verify, cancellationToken);
            // A run whose tests finished with something still open is not a pass, whatever its result lines look like.
            string? openResource = OpenHandlePreload.ResourceFrom(result);
            passed = result.StartsWith("Exit code: 0", StringComparison.Ordinal) && openResource is null;
            exitCode = ExitCodeOf(result);
            output = fullCheckOutput ? FailureLocation.ProjectRelative(result, plan.WorkingDirectory)
                : ShortenCheckOutput(FailureLocation.ProjectRelative(result, plan.WorkingDirectory));
            if (openResource is not null)
            {
                output = $"{output}\n\n{OpenHandlePreload.Explanation(openResource)}";
            }
            restored.AddRange(await RestoreUnnamedDeletionsAsync(plan, cancellationToken));
        }

        string? restoredNote = restored.Count == 0
            ? null
            : $"The fleet put back {string.Join(", ", restored.Distinct(StringComparer.OrdinalIgnoreCase))} from git: deleted while this " +
              "step ran, and no step of the plan names it. Tests and checks must not delete project files; a test that needs a " +
              "file of its own writes it under the system's temp folder.";
        if (restoredNote is not null && !passed)
        {
            output = $"{output}\n\n{restoredNote}";
        }

        if (passed && requiredFiles is { Count: > 0 })
        {
            // A named folder ("test/") counts once it exists, a pattern ("test/*.test.ts") once a file matches it.
            string[] missing = requiredFiles.Where(path => !FleetPlanContext.DeclaredExists(path)).ToArray();
            if (missing.Length > 0)
            {
                string shown = string.Join(", ", missing.Select(path => RelativeTo(plan.WorkingDirectory, path)));
                string message = $"The step's check passed, but the file(s) this step was meant to create still do not exist: {shown}.";
                _store.Update(plan.Id, current => WithStep(current, stepId, s => s with
                {
                    Status = StepStatus.Failed,
                    Note = $"Attempt {s.Attempts} did not create {shown}."
                }));
                return new StepCompletion(
                    false,
                    $"Step {stepId} is NOT done: {message} (attempt {step.Attempts}). {marker}\n\n" +
                    "Create them with write_file (in the project folder) and try again. A passing check is not enough when the work was never done.",
                    message);
            }
        }

        if (!passed)
        {
            _store.Update(plan.Id, current => WithStep(current, stepId, s => s with
            {
                Status = StepStatus.Failed,
                Note = $"Verification failed on attempt {s.Attempts}."
            }));
            return new StepCompletion(
                false,
                $"Step {stepId} is NOT done: its verify command `{step.Verify}` failed (attempt {step.Attempts}). {marker}\n{output}\n\n" +
                "Read the output, fix the cause, and try again. If you cannot fix it, say so instead of claiming it works.",
                output, ExitCode: exitCode);
        }

        if (deferCommit)
        {
            return new StepCompletion(true, $"Step {stepId} passed its approved check; waiting for the worker sync before marking it done.", output, restoredNote, exitCode);
        }

        PlanRecord updated = CommitStepDone(plan.Id, stepId, note);

        var reply = new StringBuilder();
        reply.AppendLine(step.Verify is null
            ? $"Step {stepId} marked done (it had no verify command, so nothing was checked). {marker}"
            : $"Step {stepId} verified and marked done. {marker}");
        PlanStep? next = updated.Steps.FirstOrDefault(candidate => candidate.Status != StepStatus.Done);
        reply.Append(next is null
            ? "All steps are done. Give the user a short summary of what changed."
            : $"Next: step {next.Id}, {next.Title}.");
        return new StepCompletion(true, reply.ToString(), output, restoredNote, exitCode);
    }

    public PlanRecord CommitStepDone(string planId, int stepId, string? note)
    {
        return _store.Update(planId, current =>
        {
            PlanRecord withStep = WithStep(current, stepId, s => s with
            {
                Status = StepStatus.Done,
                Note = string.IsNullOrWhiteSpace(note) ? s.Note : note.Trim(),
                CompletedUtc = DateTimeOffset.UtcNow
            });
            return withStep.Steps.All(s => s.Status == StepStatus.Done)
                ? withStep with { Status = PlanStatus.Done }
                : withStep;
        })!;
    }

    public string FailStep(string planId, int stepId, string reason)
    {
        PlanRecord? plan = _store.Get(planId?.Trim() ?? string.Empty);
        if (plan is null || plan.Steps.All(step => step.Id != stepId))
        {
            return "Error: there is no such plan or step.";
        }

        PlanRecord updated = _store.Update(plan.Id, current => WithStep(current, stepId, s => s with
        {
            Status = StepStatus.Failed,
            Note = string.IsNullOrWhiteSpace(reason) ? "Could not be completed." : reason.Trim()
        }) with { Status = PlanStatus.Blocked })!;
        return $"Plan is blocked at step {stepId}. {FleetPlanStore.Marker(updated.Id)}\n" +
               "Stop working. Tell the user what failed, what you tried, and what you would need to continue.";
    }

    private static PlanRecord WithStep(PlanRecord plan, int stepId, Func<PlanStep, PlanStep> change) =>
        plan with { Steps = plan.Steps.Select(step => step.Id == stepId ? change(step) : step).ToList() };
}
