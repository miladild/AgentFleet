using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>
/// The durable context each running plan writes into, and every call the runner makes into the plan context recorder.
/// A plan's context is remembered from the start of its run until the run ends. Without a recorder nothing is written.
/// </summary>
internal sealed class PlanRunContexts(FleetPlanStore store, PlanContextRecorder? recorder)
{
    private readonly ConcurrentDictionary<string, string> _ids = new(StringComparer.Ordinal);

    /// <summary>
    /// The context id remembered for the plan, or null when none is remembered.
    /// </summary>
    public string? Of(string planId) => _ids.TryGetValue(planId, out string? id) ? id : null;

    /// <summary>
    /// Finds or makes the plan's durable context, remembers it for the run, and writes the run's start into it. Every step and handoff
    /// is written into this context.
    /// </summary>
    public void RunStarted(string planId, PlanRecord plan, bool continuing)
    {
        if (recorder?.ResolveContext(store.Get(planId) ?? plan) is { } contextId)
        {
            _ids[planId] = contextId;
            recorder.RunStarted(contextId, store.Get(planId) ?? plan, continuing);
        }
    }

    /// <summary>
    /// Gives a plan whose worker edits were recovered after a restart its context back, without writing a run start again.
    /// </summary>
    public void Reopen(PlanRecord plan)
    {
        if (recorder?.ResolveContext(store.Get(plan.Id) ?? plan) is { } contextId)
        {
            _ids[plan.Id] = contextId;
        }
    }

    /// <summary>
    /// Marks the step as running in the plan's context. A continuing round is part of an attempt already started, so it is not written again.
    /// </summary>
    public void AttemptStarted(PlanRecord plan, PlanStep step, int attempt, string tier, bool continuing)
    {
        if (recorder is not null && Of(plan.Id) is { } contextId && !continuing)
        {
            recorder.AttemptStarted(contextId, plan, step, attempt, tier);
        }
    }

    /// <summary>
    /// Writes a step's check result into the plan's context. Returns the event id the step's handoff cites, or null when nothing was written.
    /// </summary>
    public long? CheckResult(PlanRecord plan, PlanStep step, int attempt, StepCompletion result, string? node) =>
        recorder is not null && Of(plan.Id) is { } contextId
            ? recorder.CheckResult(contextId, plan, step, new CheckAttempt(attempt, result.Done, result.Output ?? result.Message, node))
            : null;

    /// <summary>
    /// Writes a step's completion into the plan's context, with the event of its check and the machine that ran it.
    /// </summary>
    public void StepDone(PlanRecord plan, PlanStep step, long? verificationEventId, string? node)
    {
        if (recorder is not null && Of(plan.Id) is { } contextId)
        {
            recorder.StepDone(contextId, plan, step, new StepDoneEvidence(verificationEventId, node));
        }
    }

    /// <summary>
    /// Writes a step the user skipped as done, with its check marked as not run. When no context is remembered, one is resolved for the plan.
    /// </summary>
    public void StepSkipped(string planId, PlanRecord after, PlanStep step)
    {
        if (recorder is not null && (Of(planId) ?? recorder.ResolveContext(after)) is { } contextId)
        {
            recorder.StepDone(contextId, after, step, new StepDoneEvidence(VerificationEventId: null, Node: null, Skipped: true));
        }
    }

    /// <summary>
    /// Writes a blocked step into the plan's context. The plan's record is read from the store.
    /// </summary>
    public void StepBlocked(string planId, PlanStep step, string reason)
    {
        if (recorder is not null && Of(planId) is { } contextId && store.Get(planId) is { } plan)
        {
            recorder.StepBlocked(contextId, plan, step, reason);
        }
    }

    /// <summary>
    /// Writes a parked step into the plan's context. The plan's record is the one the park just wrote.
    /// </summary>
    public void StepParked(string planId, PlanRecord parked, PlanStep step, string reason)
    {
        if (recorder is not null && Of(planId) is { } contextId)
        {
            recorder.StepBlocked(contextId, parked, step, reason);
        }
    }

    /// <summary>
    /// Writes the plan's final status and note into its context.
    /// </summary>
    public void PlanFinished(string planId, string status, string note)
    {
        if (recorder is not null && Of(planId) is { } contextId && store.Get(planId) is { } plan)
        {
            recorder.PlanFinished(contextId, plan, status, note);
        }
    }

    /// <summary>
    /// Forgets the plan's context once its run has ended.
    /// </summary>
    public void Forget(string planId) => _ids.TryRemove(planId, out _);
}
