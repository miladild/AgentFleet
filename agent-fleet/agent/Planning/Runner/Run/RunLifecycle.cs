namespace AgentFleet;

/// <summary>
/// How a run starts and ends, and the run-log lines that say so: the start or resumption, the hardening options it uses,
/// the limits in effect, the hub mode, and the end with its done or stopped steps. Recovery after a restart is in Recovery/InterruptedStepRecovery.cs.
/// </summary>
internal sealed class RunLifecycle(IPlanRunStore store, HubModeLog hubMode, PlanRunContexts contexts, StepParking parking,
    PlanRunnerOptions options, RunLimits limits, Func<string?>? testWriter = null)
{
    /// <summary>The run-log kind of the line that names the hardening options a run used.</summary>
    private const string HarnessOptionsKind = "harness-options";

    /// <summary>
    /// Reads the plan-run limits for the run that starts now (see RunLimits): a change saved in Settings since the last run applies
    /// from here. Called before the run deadline is set, so a plan without one gets the run time in effect now.
    /// </summary>
    public PlanLimits ReadLimits() => limits.ReadForRun();

    /// <summary>Marks the plan running, or resumed, and opens its durable context.</summary>
    public void BeginRun(string planId, PlanRecord plan)
    {
        bool continuing = plan.Steps.Any(step => step.Status is StepStatus.Running or StepStatus.Failed or StepStatus.Parked or StepStatus.Done);
        store.Update(planId, PlanRunTransitions.ResetForResume);
        store.AddEvent(planId, RunEvents.ForPlan(continuing ? RunEventKind.Resumed : RunEventKind.RunStarted, continuing
                ? $"Continuing after {plan.Steps.Count(step => step.IsDone)} finished step(s)."
                : $"{plan.Steps.Count} step(s), working in {plan.WorkingDirectory ?? "the default folder"}. Run deadline: {plan.RunDeadlineUtc:O}."));
        LogHarnessOptions(planId);

        // The plan lives in one durable context; every step and handoff is written into it.
        contexts.RunStarted(planId, plan, continuing);
    }

    // Written once at the start of every run, so two runs can be compared knowing which parts were on and which limits held,
    // each limit with where it came from (fleet settings, the environment or the built-in default). A tests-first run also names
    // its test writer setting and whether it came from the config or the default; each tests attempt says which machine wrote.
    private void LogHarnessOptions(string planId)
    {
        string writer = options.TestFirst == TestFirstMode.On
            ? $"; test writer: {TestWriterChoice.Resolve(testWriter?.Invoke()).Describe()}"
            : string.Empty;
        store.AddEvent(planId, RunEvents.ForPlan(HarnessOptionsKind, $"{options.Harness.Describe()}; limits: {limits.Current.Describe()}{writer}"));
        hubMode.RunStarted(planId);
    }

    /// <summary>
    /// Closes the run when nothing can run now. The run is closed in one update, so a step the user retried a moment ago is not missed.
    /// Returns true when nothing is left to run; a plan with steps still open is blocked by the same update.
    /// </summary>
    public bool CloseRunIfNothingReady(string planId)
    {
        bool nothingElse = false;
        store.Update(planId, latest =>
        {
            var closure = PlanRunTransitions.BlockIfNothingReady(latest);
            nothingElse = closure.NothingReady;
            return closure.Plan;
        });
        return nothingElse;
    }

    /// <summary>Nothing more can run: says whether every step is done or which ones stopped.</summary>
    public void ReportRunEnd(string planId)
    {
        PlanRecord finished = store.Get(planId)!;
        if (finished.Steps.All(candidate => candidate.IsDone))
        {
            int reviewedSteps = finished.Steps.Count(step =>
                finished.Events?.Where(e => e.Kind == RunEventKind.StepDone && e.StepId == step.Id)
                    .LastOrDefault() is { Attempt: int attempt } && PlanEvidenceRules.ReviewPassedIn(finished, step.Id, attempt));
            store.AddEvent(planId,
                RunEvents.ForPlan(RunEventKind.PlanDone, $"Every step passed its check. Independent review: {reviewedSteps} of {finished.Steps.Count} steps."));
            contexts.PlanFinished(planId, PlanStatus.Done, "Every step passed its check.");
            parking.Notify(finished, "plan-done");
        }
        else
        {
            parking.EndWithStoppedSteps(finished);
        }
    }
}
