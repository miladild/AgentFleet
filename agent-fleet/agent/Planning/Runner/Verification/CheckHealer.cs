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

    /// <summary>The longest one audit call may run before it is cancelled.</summary>
    internal static readonly TimeSpan AuditTimeLimit = TimeSpan.FromMinutes(10);

    private readonly FleetPlanStore _store;
    private readonly IStepAgent _agent;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerServices _services;
    private readonly StepParking _parking;

    /// <summary>Takes the store, agent, logger, options and services of the runner core, and the step parking.</summary>
    public CheckHealer(PlanRunnerCore core, StepParking parking)
    {
        _store = core.Store;
        _agent = core.Agent;
        _logger = core.Logger;
        _options = core.Options;
        _services = core.Services;
        _parking = parking;
    }

    /// <summary>One check that looks broken: where it was found, the defect and output, the model's hint, and the worker that ran it.</summary>
    internal sealed record HealRequest(PlanRecord Plan, PlanStep Step, int? Attempt, string Tier, int? Rung, int? Round, CheckDefect Defect,
        string? Output, ModelBlocker? Hint, string? WorkerPlatform, string? WorkMachine);

    // The machine that audits the check, and why the hub did not, when it was the one that could have.
    private sealed record Auditor(string Tier, string? Machine, string Reason);

    /// <summary>
    /// Audits a check that looks broken and replaces it when the guard allows: the auditor (the hub's model when recovery
    /// scope and Hub mode allow it, otherwise the model of the worker that did the work) reads the project and proposes a
    /// replacement; CheckGuard decides whether to apply it. Every outcome is a run event, and a check whose original text
    /// is kept in the step's OriginalVerify.
    /// </summary>
    internal async Task<HealOutcome> HealCheckAsync(HealRequest request, CancellationToken cancellationToken)
    {
        bool hard = request.Defect.Kind is not (CheckDefectKind.TimedOut or CheckDefectKind.ReportedByModel);
        if (SkipAudit(request, hard) is { } skipped)
        {
            return skipped;
        }

        Auditor auditor = ChooseAuditor(request);
        string auditDetail = $"Auditing the check: {request.Defect.Name}. {request.Defect.Evidence}";
        NoteAudit(request, string.IsNullOrEmpty(auditor.Reason) ? auditDetail : $"{auditDetail} {auditor.Reason}", "Started");
        return await AuditProposalsAsync(request, auditor, hard, cancellationToken);
    }

    // The limits that end the step's healing before an audit starts: the step's heal count, and the idle audits after which a sign is ignored.
    private HealOutcome? SkipAudit(HealRequest request, bool hard)
    {
        PlanRunEvent[] events = _store.StepEventsSinceRetry(request.Plan.Id, request.Step.Id);
        int heals = events.Count(runEvent => runEvent.Kind == RunEventKind.CheckHealed);
        if (heals >= MaxHealsPerStep)
        {
            string limit = $"The check of step {request.Step.Id} was already changed {heals} times by the fleet, so it is not changed again.";
            NoteAudit(request, limit, "Limit");
            return hard ? Park(request.Step, request.Defect, limit) : new HealOutcome(HealKind.Continue);
        }

        int audits = events.Count(runEvent => runEvent.Kind == RunEventKind.CheckAudit && runEvent.FailureClass == "Started");
        bool idle = request.Defect.Kind != CheckDefectKind.NeverFinishes && audits - heals >= MaxIdleAuditsPerStep;
        return idle ? new HealOutcome(HealKind.Continue) : null;
    }

    // The hub audits when the plan lets it be used; otherwise the model of the machine that did the work does.
    private Auditor ChooseAuditor(HealRequest request)
    {
        string? hub = _services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Name;
        bool useHub = hub is not null && _services.AllowsHubRescue(request.Plan, request.Step);
        if (useHub)
        {
            return new Auditor(FleetTiers.Heavy, hub, string.Empty);
        }

        string reason = hub is not null ? _services.HubModeDeclineReason(request.Plan, request.Step) ?? string.Empty : string.Empty;
        return new Auditor(request.Step.Tier, request.WorkMachine ?? request.Step.Machine, reason);
    }

    // The auditor gets one proposal and, when the guard refuses it, one more that carries the refusal.
    private async Task<HealOutcome> AuditProposalsAsync(HealRequest request, Auditor auditor, bool hard, CancellationToken cancellationToken)
    {
        string original = request.Step.Verify!;
        string message = CheckAudit.BuildPrompt(request.Plan, request.Step, original, new CheckProblem(request.Defect, request.Output, request.Hint),
            CheckDefects.ShellDescription(request.WorkerPlatform, original));
        IStepSession session = _agent.OpenSession(PlanRunnerToolPolicy.CheckAuditRole);
        string? refused = null;
        for (int proposal = 1; proposal <= MaxProposalsPerAudit; proposal++)
        {
            StepAgentReply reply;
            try
            {
                reply = await SendAuditAsync(request, session, message, auditor, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return AuditUnavailable(request, exception, hard);
            }

            if (CheckAudit.ProposalFrom(reply) is not { } proposed)
            {
                return NoUsableProposal(request, reply, refused, hard);
            }

            CheckVerdict verdict = CheckGuard.Validate(_store.Get(request.Plan.Id) ?? request.Plan, request.Step, original, proposed.Check);
            if (!verdict.Accepted)
            {
                refused = $"The proposal `{proposed.Check}` was refused: {verdict.Reason}";
                NoteAudit(request, refused, "Refused");
                message = CheckAudit.RejectionMessage(proposed.Check, verdict.Reason);
                continue;
            }

            return ApplyProposal(request, proposed, verdict);
        }

        return hard ? Park(request.Step, request.Defect, refused ?? "The audit proposed no usable replacement.") : new HealOutcome(HealKind.Continue);
    }

    // The audit call, with its own time limit and the plan's hub project folder in scope. It throws when the call fails or runs past the limit.
    private static async Task<StepAgentReply> SendAuditAsync(HealRequest request, IStepSession session, string message, Auditor auditor,
        CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(AuditTimeLimit);
        using IDisposable? folder = HubProjectFolderScope.For(request.Plan.WorkingDirectory);
        return await session.SendAsync(message, auditor.Tier, auditor.Machine, limit.Token);
    }

    private HealOutcome AuditUnavailable(HealRequest request, Exception exception, bool hard)
    {
        string unavailable = exception is OperationCanceledException
            ? $"The audit of the check did not answer within {MachineAssignment.Duration(AuditTimeLimit)}."
            : $"The audit of the check could not run: {exception.Message}";
        _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the check audit failed.", request.Plan.Id, request.Step.Id);
        NoteAudit(request, unavailable, "Unavailable");
        return hard ? Park(request.Step, request.Defect, unavailable) : new HealOutcome(HealKind.Continue);
    }

    private HealOutcome NoUsableProposal(HealRequest request, StepAgentReply reply, string? refused, bool hard)
    {
        if (refused is not null)
        {
            return hard ? Park(request.Step, request.Defect, refused) : new HealOutcome(HealKind.Continue);
        }

        string none = $"The audit found no defect in the check: {RunText.Summarize(reply.Text)}";
        NoteAudit(request, none, "NoDefect");

        // A check that can never finish cannot pass, whatever the auditor thinks of it.
        return request.Defect.Kind == CheckDefectKind.NeverFinishes
            ? Park(request.Step, request.Defect, "The audit proposed no replacement.")
            : new HealOutcome(HealKind.Continue);
    }

    // A proposal the guard accepts is applied at once, unless the plan asks first, in which case the step waits for an answer.
    private HealOutcome ApplyProposal(HealRequest request, (string Check, string Why) proposed, CheckVerdict verdict)
    {
        PlanRecord plan = request.Plan;
        PlanStep step = request.Step;
        string original = step.Verify!;
        if (!PlanHealChecks.IsAuto(plan.HealChecks))
        {
            string ask = $"The fleet proposes changing the check from `{original}` to `{proposed.Check}` ({proposed.Why}). This plan is set to ask first, so the step waits.";
            NoteAudit(request, ask, "Asked");
            return Park(step, request.Defect, ask + " Approve the plan again with \"Broken checks: fix automatically\" to let the fleet apply it, change the check yourself, or skip the step.", asked: true);
        }

        _store.Update(plan.Id, current => current.WithStep(step.Id, planStep => planStep with
        {
            Verify = proposed.Check,
            OriginalVerify = planStep.OriginalVerify ?? original
        }));
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, request.Attempt, request.Tier, RunEventKind.CheckHealed, $"The check was changed because {request.Defect.Name}: {proposed.Why} ({verdict.Reason})")
                with { Rung = request.Rung, Round = request.Round, CheckBefore = original, CheckAfter = proposed.Check });
        _logger.LogInformation("Plan {PlanId} step {StepId}: check changed from `{Before}` to `{After}`.", plan.Id, step.Id, original, proposed.Check);
        return new HealOutcome(HealKind.Healed);
    }

    private void NoteAudit(HealRequest request, string detail, string failureClass) =>
        _store.AddEvent(request.Plan.Id,
            RunEvents.ForStep(request.Step.Id, request.Attempt, request.Tier, RunEventKind.CheckAudit, detail)
                with { FailureClass = failureClass, Rung = request.Rung, Round = request.Round });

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
