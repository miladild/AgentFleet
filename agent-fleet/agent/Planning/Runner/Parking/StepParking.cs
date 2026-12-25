using System.Text;

namespace AgentFleet;

/// <summary>
/// Parking: a step that cannot be finished (its repair ladder is spent, its check is broken beyond repair, the machine
/// cannot run it, it keeps failing in a way nobody understands) stops being worked on, and only the steps that depend on it
/// wait. The plan stays running while anything else can progress and is blocked only when nothing can. Waiting for a
/// machine to come back is not parking (that is the outage logic of the repair loop).
/// </summary>
internal sealed partial class StepParking
{
    private readonly IStepRetryStore _store;
    private readonly ILogger _logger;
    private readonly PlanRunnerServices _services;
    private readonly PlanRunnerClock _clock;
    // The durable context each plan's run writes into, and the calls to the context recorder.
    private readonly PlanRunContexts _contexts;
    // The limits of the run: the step clock and the attempts a step gets are read from them.
    private readonly RunLimits _limits;

    /// <summary>
    /// Parks and blocks the steps of one runner. It writes the store and the run log, logs, hands the owner its notices, and
    /// reads the clock for the run deadline and the automatic retries. It holds only what the runner gives it.
    /// </summary>
    internal StepParking(PlanRunnerCore core, PlanRunContexts contexts)
    {
        _store = core.Store;
        _logger = core.Logger;
        _services = core.Services;
        _clock = core.Clock;
        _contexts = contexts;
        _limits = core.Limits;
    }

    /// <summary>
    /// Parks the step: it keeps its reason, the plan goes on, and the user is told once. Unless the plan's automatic retries
    /// (see TryRetryAutomatically) or the hub's one last try (see TryHubLastTry) give it another go first, the step is then the
    /// user's to retry or skip. Cause is a few fixed words for the notice, never output.
    /// </summary>
    internal void ParkStep(PlanRecord plan, PlanStep step, string note, ParkCause cause, string? reason = null)
    {
        reason ??= note;
        PlanRecord latest = _store.Get(plan.Id) ?? plan;
        IReadOnlyList<StepPass> passes = StepPass.Of(latest, step.Id);
        // Nothing comes after the hub's last try, whatever is left of the retry budget.
        bool mayGoOn = cause.Retryable && !passes[^1].IsHubLastTry;
        bool wouldRepeat = mayGoOn && RetryOutlook.WouldRepeat(latest, step, passes, _services);
        if (mayGoOn && !DeadlinePassed(latest) &&
            ((!wouldRepeat && TryRetryAutomatically(latest, step, passes, cause, reason)) || TryHubLastTry(latest, step, passes, reason)))
        {
            return;
        }

        if (IsFailingCheck(cause) || cause == ParkCause.HubUnavailable)
        {
            reason += ParkAdvice.For(latest, step, passes, _services);
        }

        if (wouldRepeat && passes.Count <= PlanAutoRetry.For(latest, step))
        {
            reason += " It was not tried again automatically, because another pass would have repeated the last one.";
        }

        PlanRecord? parked = _store.Update(plan.Id, current => PlanRunTransitions.ParkStep(current, step.Id, note));
        if (parked is not null)
        {
            _contexts.StepParked(plan.Id, parked, step, reason);
        }

        _store.AddEvent(plan.Id, RunEvents.ParkedStep(step, reason, cause.Text));
        _logger.LogWarning("Plan {PlanId} step {StepId} ({Title}) is parked: {Cause}.", plan.Id, step.Id, step.Title, cause.Text);
        if (parked is not null)
        {
            Notify(parked, "step-parked", step, cause.Text);
        }
    }

    /// <summary>
    /// A plan left to run unattended should not wait for a person over a step that a second pass can finish. Instead of
    /// parking, the step gets a fresh repair ladder (the user's own Retry, done by the runner), starting from the project as
    /// the best round left it and with what went wrong in front of the model. It is bounded: the plan's budget of automatic
    /// retries for this step (a retry by the user starts it afresh), and by ParkStep the causes a second pass can mend and the run deadline.
    /// A pass that would only repeat the last one is not asked for (see RetryOutlook). Nobody is told: the step is not stopped.
    /// </summary>
    private bool TryRetryAutomatically(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, ParkCause cause, string reason)
    {
        int budget = PlanAutoRetry.For(plan, step);
        int used = passes.Count - 1;
        string detail;
        if (used < budget)
        {
            detail = $"{reason} Trying it again automatically (retry {used + 1} of {budget}) with a fresh repair ladder, from the project as the best round left it.";
        }
        else if (ProgressExtra(passes, cause, budget, used) is { } progress)
        {
            detail = $"{reason} Trying it again: the failing checks went down from {progress.From} to {progress.To}, so this step is getting better " +
                     $"(extra retry {used - budget + 1} of at most {PlanAutoRetry.MaxProgressRetries} beyond the {budget} usual) with a fresh repair ladder, from the project as the best round left it.";
        }
        else
        {
            return false;
        }

        _store.RetryStepAutomatically(plan.Id, step.Id, detail);
        _logger.LogWarning("Plan {PlanId} step {StepId} ({Title}) is retried automatically ({Used} of {Budget}): {Cause}.",
            plan.Id, step.Id, step.Title, used + 1, budget, cause.Text);
        return true;
    }

    /// <summary>
    /// In Conservative mode the hub is a fallback that helps once: when the workers have used up all their tries, the step goes to
    /// the hub for one attempt. The run log keeps that the try was given, so there is no second one after a restart; a retry by the user
    /// starts everything afresh. A step the hub already worked on gets none. Whether the hub is ready is checked when the try starts.
    /// </summary>
    private bool TryHubLastTry(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, string reason)
    {
        if (_services.HubName is not { } hub || !_services.AllowsHubLastTry(plan, step) || passes.Any(pass => pass.Used(hub)))
        {
            return false;
        }

        _store.StartHubLastTry(plan.Id, step.Id, hub,
            $"The hub ({hub}) takes one last try, because the workers have used up all their tries. Hub mode is Conservative, so it gets one attempt, " +
            $"from the project as the best round left it. {reason}");
        _logger.LogWarning("Plan {PlanId} step {StepId} ({Title}) goes to the hub {Hub} for one last try.", plan.Id, step.Id, step.Title, hub);
        return true;
    }

    private bool DeadlinePassed(PlanRecord plan) => plan.RunDeadlineUtc is { } deadline && _clock.UtcNow() >= deadline;

    // An extra retry beyond the budget: only for a check that keeps failing (never a hang or a killed check), only when the plan
    // allows automatic retries at all, and only while the best round of each pass has fewer failing checks than the pass before.
    private static (int From, int To)? ProgressExtra(IReadOnlyList<StepPass> passes, ParkCause cause, int budget, int used)
    {
        if (budget <= 0 || used - budget >= PlanAutoRetry.MaxProgressRetries || !IsFailingCheck(cause))
        {
            return null;
        }

        return ProgressRetry.Converging(passes);
    }

    private static bool IsFailingCheck(ParkCause cause) => cause == ParkCause.CheckKeptFailing || cause == ParkCause.TestSuspect;

    /// <summary>
    /// Nothing more can run and some steps did not finish: the plan is blocked, with the first parked step's reason, the
    /// steps that were not run because they wait for it, and one notice. The steps that did finish stay done.
    /// </summary>
    internal void EndWithStoppedSteps(PlanRecord plan)
    {
        PlanStep[] stopped = [.. plan.Steps.Where(step => step.IsStopped)];
        PlanStep[] waiting = [.. plan.Steps.Where(step => step.Status == StepStatus.Pending)];
        PlanStep? first = stopped.FirstOrDefault();
        int done = plan.Steps.Count(step => step.IsDone);

        var detail = new StringBuilder();
        if (first is null)
        {
            detail.Append("Nothing more can run.");
        }
        else
        {
            PlanRunEvent? parkedEvent = (plan.Events ?? []).LastOrDefault(runEvent => runEvent.Kind == RunEventKind.StepParked && runEvent.StepId == first.Id);
            detail.Append(parkedEvent?.Detail ?? first.Note ?? $"Step {first.Id} ({first.Title}) did not pass its check.");
        }

        if (stopped.Length > 1)
        {
            detail.Append($"\n\nAlso stopped: {Numbered(stopped.Skip(1))}.");
        }

        if (waiting.Length > 0)
        {
            detail.Append($"\n\nNot run, because they wait for a step that stopped: {Numbered(waiting)}.");
        }

        // The summary first: the blocked line stays the last event of the run, where the live view and the reports look for it.
        _store.AddEvent(plan.Id, RunEvents.ForPlan(RunEventKind.PlanNeedsAttention, $"{done} of {plan.Steps.Count} steps are done. " +
                    (stopped.Length > 0 ? $"Stopped, waiting for you to retry or skip: {Numbered(stopped)}. " : string.Empty) +
                    (waiting.Length > 0 ? $"Not run, waiting on them: {Numbered(waiting)}." : string.Empty)));
        _store.AddEvent(plan.Id, RunEvents.ForStep(first?.Id, null, null, RunEventKind.PlanBlocked, detail.ToString()));
        _logger.LogWarning("Plan {PlanId} ended with {Stopped} stopped and {Waiting} waiting step(s).", plan.Id, stopped.Length, waiting.Length);
        Notify(plan, "plan-needs-attention", first, "stopped-steps");
    }

    private static string Numbered(IEnumerable<PlanStep> steps) =>
        string.Join(", ", steps.Select(step => $"#{step.Id} ({step.Title})"));

    /// <summary>Hands the owner one notice for a moment of the run. The notifier never blocks the run and never throws into it.</summary>
    internal void Notify(PlanRecord plan, string kind, PlanStep? step = null, string? cause = null)
    {
        if (_services.Notifier is null)
        {
            return;
        }

        try
        {
            PlanRecord latest = _store.Get(plan.Id) ?? plan;
            _services.Notifier.Notify(new PlanNotice(kind,
                new NoticePlan(plan.Id, plan.Title, latest.Steps.Count(candidate => candidate.IsDone),
                    latest.Steps.Count(candidate => candidate.IsStopped), latest.Steps.Count),
                new NoticeStep(step?.Id, step?.Title), cause, _clock.UtcNow()));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "A plan notice could not be handed over.");
        }
    }
}
