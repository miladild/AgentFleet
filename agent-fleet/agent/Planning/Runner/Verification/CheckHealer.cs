namespace AgentFleet;

/// <summary>
/// Self-healing of what is not the work: a check that cannot run or finish (healed by an audit and a guard, see
/// CheckGuard) and a machine that lacks the project's own dependencies (repaired by the environment doctor). A check that
/// ran and failed on its merits never comes through here.
/// </summary>
internal sealed partial class CheckHealer
{
    /// <summary>The most times the fleet changes one step's check before it stops and asks.</summary>
    public const int MaxHealsPerStep = 2;

    // Audits that changed nothing (the check was found sound, or no proposal was usable): after two, a sign is ignored for the
    // rest of the step, so a slow test suite or a false alarm does not cost a call to the hub every round. A check that can
    // never finish is not ignored: it cannot pass whatever else is true.
    private const int MaxIdleAuditsPerStep = 2;

    // The proposal and, when the guard refuses it, one more with the reason.
    private const int MaxProposalsPerAudit = 2;

    internal static readonly TimeSpan AuditTimeLimit = TimeSpan.FromMinutes(10);

    private readonly FleetPlanStore _store;
    private readonly IStepAgent _agent;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly StepParking _parking;

    public CheckHealer(
        FleetPlanStore store,
        IStepAgent agent,
        ILogger logger,
        PlanRunnerOptions options,
        PlanRunnerServices services,
        StepParking parking)
    {
        _store = store;
        _agent = agent;
        _logger = logger;
        _options = options;
        _services = services;
        _parking = parking;
    }

    /// <summary>
    /// Audits a check that looks broken and replaces it when the guard allows: the auditor (the hub's model when recovery
    /// scope and Hub mode allow it, otherwise the model of the worker that did the work) reads the project and proposes a
    /// replacement; CheckGuard decides whether to apply it. Every outcome is a run event, and a check whose original text
    /// is kept in the step's OriginalVerify.
    /// </summary>
    internal async Task<HealOutcome> HealCheckAsync(
        PlanRecord plan, PlanStep step, int? attempt, string tier, int? rung, int? round, string? workerPlatform, string? workMachine,
        CheckDefect defect, string? output, ModelBlocker? hint, CancellationToken cancellationToken)
    {
        string original = step.Verify!;
        PlanRunEvent[] events = _store.StepEventsSinceRetry(plan.Id, step.Id);
        bool hard = defect.Kind is not (CheckDefectKind.TimedOut or CheckDefectKind.ReportedByModel);
        int heals = events.Count(runEvent => runEvent.Kind == RunEventKind.CheckHealed);

        void Note(string detail, string failureClass) =>
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckAudit, tier, detail: detail, failureClass: failureClass, rung: rung, round: round);

        if (heals >= MaxHealsPerStep)
        {
            string limit = $"The check of step {step.Id} was already changed {heals} times by the fleet, so it is not changed again.";
            Note(limit, "Limit");
            return hard ? Park(step, defect, limit) : new HealOutcome(HealKind.Continue);
        }

        int audits = events.Count(runEvent => runEvent.Kind == RunEventKind.CheckAudit && runEvent.FailureClass == "Started");
        if (defect.Kind != CheckDefectKind.NeverFinishes && audits - heals >= MaxIdleAuditsPerStep)
        {
            return new HealOutcome(HealKind.Continue);
        }

        string? hub = _services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;
        bool useHub = hub is not null && _services.AllowsHubRescue(plan, step);
        string auditTier = useHub ? FleetTiers.Heavy : step.Tier;
        string? auditMachine = useHub ? hub : workMachine ?? step.Machine;

        string reason = hub is not null && !useHub ? _services.HubModeDeclineReason(plan, step) ?? string.Empty : string.Empty;
        string auditDetail = $"Auditing the check: {defect.Name}. {defect.Evidence}";
        Note(string.IsNullOrEmpty(reason) ? auditDetail : $"{auditDetail} {reason}", "Started");

        string message = CheckAudit.BuildPrompt(plan, step, original, defect, output, CheckDefects.ShellDescription(workerPlatform, original), hint);
        IStepSession session = _agent.OpenSession(PlanRunnerToolPolicy.CheckAuditRole);
        string? refused = null;
        for (int proposal = 1; proposal <= MaxProposalsPerAudit; proposal++)
        {
            StepAgentReply reply;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(AuditTimeLimit);
                using IDisposable? folder = HubProjectFolderScope.For(plan);
                reply = await session.SendAsync(message, auditTier, auditMachine, limit.Token);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                string unavailable = exception is OperationCanceledException
                    ? $"The audit of the check did not answer within {MachineAssignment.Duration(AuditTimeLimit)}."
                    : $"The audit of the check could not run: {exception.Message}";
                _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the check audit failed.", plan.Id, step.Id);
                Note(unavailable, "Unavailable");
                return hard ? Park(step, defect, unavailable) : new HealOutcome(HealKind.Continue);
            }

            if (CheckAudit.ProposalFrom(reply) is not { } proposed)
            {
                if (refused is not null)
                {
                    return hard ? Park(step, defect, refused) : new HealOutcome(HealKind.Continue);
                }

                string none = $"The audit found no defect in the check: {RunText.Summarize(reply.Text)}";
                Note(none, "NoDefect");

                // A check that can never finish cannot pass, whatever the auditor thinks of it.
                return defect.Kind == CheckDefectKind.NeverFinishes
                    ? Park(step, defect, "The audit proposed no replacement.")
                    : new HealOutcome(HealKind.Continue);
            }

            CheckVerdict verdict = CheckGuard.Validate(_store.Get(plan.Id) ?? plan, step, original, proposed.Check);
            if (!verdict.Accepted)
            {
                refused = $"The proposal `{proposed.Check}` was refused: {verdict.Reason}";
                Note(refused, "Refused");
                message = CheckAudit.RejectionMessage(proposed.Check, verdict.Reason);
                continue;
            }

            if (!PlanHealChecks.IsAuto(plan.HealChecks))
            {
                string ask = $"The fleet proposes changing the check from `{original}` to `{proposed.Check}` ({proposed.Why}). This plan is set to ask first, so the step waits.";
                Note(ask, "Asked");
                return Park(step, defect, ask + " Approve the plan again with \"Broken checks: fix automatically\" to let the fleet apply it, change the check yourself, or skip the step.", asked: true);
            }

            _store.Update(plan.Id, current => current.WithStep(step.Id, planStep => planStep with
            {
                Verify = proposed.Check,
                OriginalVerify = planStep.OriginalVerify ?? original
            }));
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckHealed, tier,
                detail: $"The check was changed because {defect.Name}: {proposed.Why} ({verdict.Reason})",
                rung: rung, round: round, checkBefore: original, checkAfter: proposed.Check);
            _logger.LogInformation("Plan {PlanId} step {StepId}: check changed from `{Before}` to `{After}`.", plan.Id, step.Id, original, proposed.Check);
            return new HealOutcome(HealKind.Healed);
        }

        return hard ? Park(step, defect, refused ?? "The audit proposed no usable replacement.") : new HealOutcome(HealKind.Continue);
    }

    private static HealOutcome Park(PlanStep step, CheckDefect defect, string detail, bool asked = false)
    {
        // A step set to ask first is waiting for an answer, not stuck.
        string reason = asked
            ? $"Step {step.Id} ({step.Title}): {defect.Name}. Check: `{step.Verify}`. {defect.Evidence} {detail}"
            : $"Step {step.Id} ({step.Title}): {defect.Name}, and the fleet could not change it by itself. Check: `{step.Verify}`. {defect.Evidence} {detail} " +
              "Change the step's check to one that works, or skip the step, then approve the plan again.";
        return new HealOutcome(HealKind.Park, reason.Replace("  ", " "));
    }
}
