using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>
/// The durable context each running plan writes into, and every call the runner makes into the plan context recorder.
/// A plan's context is remembered from the start of its run until the run ends. Without a recorder nothing is written.
/// </summary>
internal sealed class PlanRunContexts(FleetPlanStore store, PlanContextRecorder? recorder)
{
    private readonly ConcurrentDictionary<string, string> _ids = new(StringComparer.Ordinal);

    // The plan's remembered context id, or null when none is remembered.
    public string? Of(string planId) => _ids.TryGetValue(planId, out string? id) ? id : null;

    // The plan lives in one durable context; every step and handoff is written into it. The context is found or made here and
    // remembered for the run, then the run's start is written into it.
    public void RunStarted(string planId, PlanRecord plan, bool continuing)
    {
        if (recorder?.ResolveContext(store.Get(planId) ?? plan) is { } contextId)
        {
            _ids[planId] = contextId;
            recorder.RunStarted(contextId, store.Get(planId) ?? plan, continuing);
        }
    }

    // A plan whose worker edits were recovered after a restart gets its context back. No run start is written again.
    public void Reopen(PlanRecord plan)
    {
        if (recorder?.ResolveContext(store.Get(plan.Id) ?? plan) is { } contextId)
        {
            _ids[plan.Id] = contextId;
        }
    }

    // Marks the step as running in the plan's context. A continuing round is part of an attempt already started, so it is not written again.
    public void AttemptStarted(PlanRecord plan, PlanStep step, int attempt, string tier, bool continuing)
    {
        if (recorder is not null && Of(plan.Id) is { } contextId && !continuing)
        {
            recorder.AttemptStarted(contextId, plan, step, attempt, tier);
        }
    }

    // Writes a step's check result into the plan's context. Returns the event id the step's handoff cites, or null when nothing was written.
    public long? CheckResult(PlanRecord plan, PlanStep step, int attempt, StepCompletion result, string? node) =>
        recorder is not null && Of(plan.Id) is { } contextId
            ? recorder.CheckResult(contextId, plan, step, new CheckAttempt(attempt, result.Done, result.Output ?? result.Message, node))
            : null;

    public void StepDone(PlanRecord plan, PlanStep step, long? verificationEventId, string? node)
    {
        if (recorder is not null && Of(plan.Id) is { } contextId)
        {
            recorder.StepDone(contextId, plan, step, new StepDoneEvidence(verificationEventId, node));
        }
    }

    // A step the user skipped is written as done with its check marked as not run. When no context is remembered, one is resolved for the plan.
    public void StepSkipped(string planId, PlanRecord after, PlanStep step)
    {
        if (recorder is not null && (Of(planId) ?? recorder.ResolveContext(after)) is { } contextId)
        {
            recorder.StepDone(contextId, after, step, new StepDoneEvidence(VerificationEventId: null, Node: null, Skipped: true));
        }
    }

    // A step that was blocked: the plan's record is read from the store.
    public void StepBlocked(string planId, PlanStep step, string reason)
    {
        if (recorder is not null && Of(planId) is { } contextId && store.Get(planId) is { } plan)
        {
            recorder.StepBlocked(contextId, plan, step, reason);
        }
    }

    // A step that was parked: the plan's record is the one the park just wrote.
    public void StepParked(string planId, PlanRecord parked, PlanStep step, string reason)
    {
        if (recorder is not null && Of(planId) is { } contextId)
        {
            recorder.StepBlocked(contextId, parked, step, reason);
        }
    }

    public void PlanFinished(string planId, string status, string note)
    {
        if (recorder is not null && Of(planId) is { } contextId && store.Get(planId) is { } plan)
        {
            recorder.PlanFinished(contextId, plan, status, note);
        }
    }

    // The run has ended: the plan's context is no longer remembered.
    public void Forget(string planId) => _ids.TryRemove(planId, out _);
}
