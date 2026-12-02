namespace AgentFleet;

/// <summary>
/// What the plan runner writes into the durable record. Each plan runs inside one context (the chat it
/// was proposed in, or a fresh one), each step is a task in it, and at every step boundary the runner
/// leaves a structured handoff for whichever agent does the next piece: the goal, what is done and how it
/// was verified, the files produced (with hashes, so a later change is noticed), the decisions that are
/// still in force, and exactly what to do next. Nothing here can fail a plan: the record is written
/// best-effort and problems are logged.
/// </summary>
internal sealed partial class PlanContextRecorder
{
    private readonly FleetContextStore _store;
    private readonly FleetPlanStore _plans;
    private readonly ILogger _logger;

    /// <summary>Creates a recorder that writes plan events and checkpoints to the given context store.</summary>
    public PlanContextRecorder(FleetContextStore store, FleetPlanStore plans, ILogger logger)
    {
        _store = store;
        _plans = plans;
        _logger = logger;
    }

    /// <summary>The plan's context id, created and remembered on the plan if it has none yet.</summary>
    public string? ResolveContext(PlanRecord plan)
    {
        try
        {
            string contextId = FleetRequestContext.IsValidContextId(plan.ContextId) ? plan.ContextId! : Guid.NewGuid().ToString("D");
            if (contextId != plan.ContextId)
            {
                _plans.Update(plan.Id, current => current with { ContextId = contextId });
            }

            // A chat that already has a title keeps it; only a context made for the plan is named after it.
            _store.EnsureContext(contextId, _store.GetContext(contextId) is null ? $"Plan: {plan.Title}" : null);
            return contextId;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not open a durable context for plan {PlanId}.", plan.Id);
            return null;
        }
    }

    /// <summary>Records the plan and each of its steps as tasks in the context, and a run-start or run-resumed event.</summary>
    public void RunStarted(string contextId, PlanRecord plan, bool continuing) =>
        Try(plan, "run start", () =>
        {
            string planTask = FleetPlanContext.PlanTaskId(plan.Id);
            _store.UpsertTask(contextId, planTask, new FleetTaskDetails("plan", PlanStatus.Running, plan.Title));
            foreach (PlanStep step in plan.Steps)
            {
                _store.UpsertTask(contextId, FleetPlanContext.StepTaskId(plan.Id, step.Id),
                    new FleetTaskDetails("step", step.IsDone ? StepStatus.Done : StepStatus.Pending, $"{step.Id}. {step.Title}", planTask));
            }

            Transition(contextId, plan, null, PlanStatus.Running, continuing
                ? "Run resumed (after a stop or a restart)."
                : $"Run started: {plan.Steps.Count} step(s) in {plan.WorkingDirectory ?? "the default folder"}.");
            _store.SaveCheckpoint(contextId, planTask, continuing ? "plan-resumed" : "plan-started", State(plan));
        });

    /// <summary>Marks the step as running and notices any recorded file that changed or vanished since.</summary>
    public IReadOnlyList<ArtifactVerification> AttemptStarted(string contextId, PlanRecord plan, PlanStep step, int attempt, string tier)
    {
        try
        {
            _store.UpsertTask(contextId, FleetPlanContext.StepTaskId(plan.Id, step.Id),
                new FleetTaskDetails("step", StepStatus.Running, $"{step.Id}. {step.Title}", FleetPlanContext.PlanTaskId(plan.Id)));
            Transition(contextId, plan, step, StepStatus.Running, $"Attempt {attempt} on the {tier} tier.");
            return _store.RecordArtifactDivergences(contextId, FleetPlanContext.StepTaskId(plan.Id, step.Id));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not record the start of plan {PlanId} step {StepId}.", plan.Id, step.Id);
            return [];
        }
    }

    /// <summary>Appends the step's check result as a verification event; returns its event id, or null when the write failed.</summary>
    public long? CheckResult(string contextId, PlanRecord plan, PlanStep step, CheckAttempt check)
    {
        try
        {
            return _store.AppendEvent(
                contextId,
                FleetContextEventKind.Verification,
                new
                {
                    command = step.Verify,
                    passed = check.Passed,
                    attempt = check.Attempt,
                    output = ContextText.Clip(check.Output, 1200)
                },
                new FleetEventAttribution(FleetPlanContext.StepTaskId(plan.Id, step.Id), Actor: "runner", Agent: "plan-runner", Node: check.Node));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not record the check of plan {PlanId} step {StepId}.", plan.Id, step.Id);
            return null;
        }
    }

    /// <summary>Marks the step and its plan as failed or blocked in the context, with the reason as an error event.</summary>
    public void StepBlocked(string contextId, PlanRecord plan, PlanStep step, string reason) =>
        Try(plan, "block", () =>
        {
            _store.UpsertTask(contextId, FleetPlanContext.StepTaskId(plan.Id, step.Id),
                new FleetTaskDetails("step", StepStatus.Failed, $"{step.Id}. {step.Title}", FleetPlanContext.PlanTaskId(plan.Id)));
            _store.UpsertTask(contextId, FleetPlanContext.PlanTaskId(plan.Id), new FleetTaskDetails("plan", PlanStatus.Blocked, plan.Title));
            Transition(contextId, plan, step, PlanStatus.Blocked, reason);
            _store.AppendEvent(contextId, FleetContextEventKind.Error, new { message = reason },
                new FleetEventAttribution(FleetPlanContext.StepTaskId(plan.Id, step.Id), Actor: "runner", Agent: "plan-runner"));
            _store.SaveCheckpoint(contextId, FleetPlanContext.PlanTaskId(plan.Id), "plan-blocked", State(_plans.Get(plan.Id) ?? plan));
        });

    /// <summary>Records the plan's final status in the context and saves a checkpoint of the plan's state.</summary>
    public void PlanFinished(string contextId, PlanRecord plan, string status, string note) =>
        Try(plan, "finish", () =>
        {
            _store.UpsertTask(contextId, FleetPlanContext.PlanTaskId(plan.Id), new FleetTaskDetails("plan", status, plan.Title));
            Transition(contextId, plan, null, status, note);
            _store.SaveCheckpoint(contextId, FleetPlanContext.PlanTaskId(plan.Id), $"plan-{status}", State(_plans.Get(plan.Id) ?? plan));
        });

    private void Transition(string contextId, PlanRecord plan, PlanStep? step, string to, string note) =>
        _store.AppendEvent(
            contextId,
            FleetContextEventKind.PlanTransition,
            new { planId = plan.Id, stepId = step?.Id, to, note = ContextText.Clip(note, 400) },
            new FleetEventAttribution(step is null ? FleetPlanContext.PlanTaskId(plan.Id) : FleetPlanContext.StepTaskId(plan.Id, step.Id),
            Actor: "runner", Agent: "plan-runner"));

    private static object State(PlanRecord plan) => new
    {
        planId = plan.Id,
        status = plan.Status,
        steps = plan.Steps.Select(s => new { s.Id, s.Status, s.Attempts }).ToArray()
    };

    private void Try(PlanRecord plan, string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not record {What} for plan {PlanId} in its context.", what, plan.Id);
        }
    }
}
