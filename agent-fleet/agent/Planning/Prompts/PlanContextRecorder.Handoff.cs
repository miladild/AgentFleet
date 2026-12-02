namespace AgentFleet;

internal sealed partial class PlanContextRecorder
{
    /// <summary>The step passed: record its files, leave the handoff for the next step, checkpoint.</summary>
    public void StepDone(string contextId, PlanRecord plan, PlanStep step, long? verificationEventId, string? node, bool skipped = false)
    {
        try
        {
            PlanRecord fresh = _plans.Get(plan.Id) ?? plan;
            string stepTask = FleetPlanContext.StepTaskId(plan.Id, step.Id);
            IReadOnlyList<FleetArtifact> artifacts = RecordStepFiles(contextId, fresh, step, stepTask);

            _store.UpsertTask(contextId, stepTask, new FleetTaskDetails("step", StepStatus.Done, $"{step.Id}. {step.Title}", FleetPlanContext.PlanTaskId(plan.Id)));
            Transition(contextId, fresh, step, StepStatus.Done, step.Note ?? "Step passed its check.");

            HandoffEnvelope envelope = BuildStepHandoff(contextId, plan, fresh, step, skipped, node, verificationEventId, artifacts);
            _store.SaveHandoff(envelope);
            _store.SaveCheckpoint(contextId, stepTask, "step-done", State(fresh));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not record the completion of plan {PlanId} step {StepId}.", plan.Id, step.Id);
        }
    }

    private HandoffEnvelope BuildStepHandoff(string contextId, PlanRecord plan, PlanRecord fresh, PlanStep step, bool skipped, string? node,
        long? verificationEventId, IReadOnlyList<FleetArtifact> artifacts)
    {
        string stepTask = FleetPlanContext.StepTaskId(plan.Id, step.Id);
        PlanStep? next = fresh.Steps.FirstOrDefault(candidate => !candidate.IsDone && candidate.Id != step.Id);
        IReadOnlyList<FleetContextEvent> pinned = _store.EventsOfKinds(contextId, [FleetContextEventKind.Decision], 30, pinnedOnly: true);
        IReadOnlyList<FleetContextEvent> earlierFailures = EarlierFailures(contextId, stepTask);

        return new HandoffEnvelope(
            Version: 1,
            ContextId: contextId,
            TaskId: next is null ? FleetPlanContext.PlanTaskId(plan.Id) : FleetPlanContext.StepTaskId(plan.Id, next.Id),
            FromAgent: skipped ? $"step {step.Id}, skipped by the user" : $"step {step.Id}{(node is null ? string.Empty : $" on {node}")}",
            ToAgent: next?.Title,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Goal: fresh.Goal,
            CurrentTask: next is null ? "The plan is complete." : $"{next.Id}. {next.Title}",
            Constraints: fresh.Assumptions.Concat(pinned.Where(e => ContextText.String(e.Payload, "category") == "constraint")
                .Select(e => ContextText.Clip(ContextText.String(e.Payload, "text"), 300))).ToList(),
            Decisions: pinned.Where(e => ContextText.String(e.Payload, "category") != "constraint")
                .Select(e => ContextText.Clip(ContextText.String(e.Payload, "text"), 300)).ToList(),
            CompletedWork: fresh.Steps.Where(s => s.IsDone)
                .Select(s => $"{s.Id}. {s.Title}{(string.IsNullOrWhiteSpace(s.Note) ? string.Empty : $": {ContextText.Clip(s.Note, 200)}")}").ToList(),
            ArtifactIds: artifacts.Select(artifact => artifact.Id).ToList(),
            VerificationEvidence: VerificationEvidence(step, skipped, earlierFailures),
            OpenQuestions: fresh.OpenQuestions,
            Risks: fresh.Risks,
            NextAction: next is null
                ? "Nothing left to do; summarise the result for the user."
                : $"Do step {next.Id}, {next.Title}. {ContextText.Clip(next.Detail, 400)}",
            CompletionCondition: next is null
                ? "All steps have passed their checks."
                : next.Verify is null ? "No automatic check; finish when the step's work is done." : $"`{next.Verify}` succeeds.",
            SourceEventIds: SourceEvents(verificationEventId, artifacts, pinned, earlierFailures));
    }

    // The final check decides whether this step is done, but it does not erase the failed attempts that got it
    // there. Those are carried into the next agent's handoff.
    private IReadOnlyList<FleetContextEvent> EarlierFailures(string contextId, string stepTask) =>
        _store.EventsOfKinds(contextId, [FleetContextEventKind.Verification, FleetContextEventKind.Error], 200)
            .Where(e => e.TaskId == stepTask &&
                (e.Kind == FleetContextEventKind.Error || ContextText.Bool(e.Payload, "passed") == false))
            .TakeLast(7)
            .ToList();

    private static List<string> VerificationEvidence(PlanStep step, bool skipped, IReadOnlyList<FleetContextEvent> earlierFailures)
    {
        var evidence = earlierFailures.Select(e => ContextText.Clip(ContextText.Describe(e), 400)).ToList();
        evidence.Add(skipped
            ? $"Step {step.Id} was skipped by the user and its check was NOT run: do not assume its work is there, check the files it names."
            : step.Verify is null
                ? $"Step {step.Id} had no automatic check."
                : $"Step {step.Id}: `{step.Verify}` passed.");
        return evidence;
    }

    private static List<long> SourceEvents(long? verificationEventId, IReadOnlyList<FleetArtifact> artifacts,
        IReadOnlyList<FleetContextEvent> pinned, IReadOnlyList<FleetContextEvent> earlierFailures)
    {
        var events = new List<long>();
        if (verificationEventId is { } verification)
        {
            events.Add(verification);
        }

        events.AddRange(artifacts.Where(artifact => artifact.ProducingEventId is not null).Select(artifact => artifact.ProducingEventId!.Value));
        events.AddRange(pinned.Select(e => e.Id));
        events.AddRange(earlierFailures.Select(e => e.Id));
        return events.Distinct().ToList();
    }
}
