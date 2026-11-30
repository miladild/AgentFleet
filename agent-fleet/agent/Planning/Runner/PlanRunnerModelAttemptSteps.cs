namespace AgentFleet;

// The steps of one model attempt that run before the model is called or after its reply. RunModelAttemptAsync keeps the
// worker staging, the ambient scopes, the catch blocks and the finally block, because they share the locals they assign.
internal sealed partial class PlanRunner
{
    // The machine a tests step's model runs on, and whether the hub was turned away from writing it.
    private sealed record TestsWriterRoute(string? ModelMachine, bool HubDeclined);

    // Marks the step running in the store. Returns the plan and step as the store holds them now, or the ones passed in when
    // the store has no record of the plan.
    private (PlanRecord Plan, PlanStep Step) ClaimAttemptStep(PlanRecord plan, PlanStep step, int attempt)
    {
        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
        PlanRecord? claimed = _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id, s => s with
        {
            Status = StepStatus.Running,
            Attempts = Math.Max(s.Attempts, attempt),
            StartedUtc = s.StartedUtc ?? startedUtc
        }));
        if (claimed is null)
        {
            return (plan, step);
        }

        return (claimed, claimed.Steps.Single(candidate => candidate.Id == step.Id));
    }

    // The machine the worker workspace is staged on: the one named by the caller or the step, or on a retry a machine other than
    // the one that failed. A continuing conversation keeps the machine it has.
    private async Task<(string? Machine, string? RetryRoute)> ChooseAttemptMachineAsync(PlanRecord plan, PlanStep step, string tier,
        bool continuing, string? workspaceOverride, CancellationToken cancellationToken)
    {
        string? machine = workspaceOverride ?? step.Machine;
        string? retryRoute = null;
        if (machine is null && !continuing && HasPriorAttempt(plan.Id, step.Id))
        {
            (machine, retryRoute) = await SelectRetryMachineAsync(plan, step, tier, cancellationToken);

            // "Could not move off this machine" is true of most retries (a fleet has one worker per tier) and means
            // nothing to the model; the note is for the log and the prompt only when the workspace really moved.
            if (machine is null)
            {
                retryRoute = null;
            }
        }

        return (machine, retryRoute);
    }

    // A tests step is written on the test writer node. The hub is turned away when recovery scope or fleet mode does not allow
    // it, and then the first heavy-tier node that is not the hub does the writing.
    private TestsWriterRoute RouteTestsWriter(PlanRecord plan, PlanStep step, string? fallbackHub)
    {
        string? writer = _testWriterNode?.Invoke() ?? fallbackHub;
        bool hubDeclined = writer is not null && string.Equals(writer, fallbackHub, StringComparison.OrdinalIgnoreCase) && !HubRescueAllowed(plan, step);
        string? modelMachine = hubDeclined
            ? _fleetOptions?.Nodes.FirstOrDefault(node => !node.Fallback && !node.Vision && node.Tier == FleetTiers.Heavy)?.Name
            : writer;
        return new TestsWriterRoute(modelMachine, hubDeclined);
    }

    // The files of the step go into the first message of a conversation. A follow-up message needs none, and neither does a brief
    // that already has the packet in it. A retry on a small window gets none either: its first message is never shortened, and the
    // files it reads can be.
    private async Task<string> LoadAttemptFileContextAsync(PlanRecord plan, PlanStep step, string? machine, string? modelMachine, string tier,
        bool continuing, RoundContext conversation, string? lastFailure, CancellationToken cancellationToken)
    {
        int? answerWindow = ContextWindowOf(modelMachine ?? machine, tier);
        return continuing || conversation.BriefIsPacket || lastFailure is not null && SmallWindow(answerWindow)
            ? string.Empty
            : await LoadStepFileContextAsync(plan, step,
                MachineProfile.StepFileCharacterBudget(answerWindow, MaxStepContextCharacters),
                cancellationToken);
    }

    // Logs once per attempt that the web tools are offered to the step's model from this round.
    private void RecordWebLookupOffered(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        RoundContext conversation)
    {
        if (!(_store.Get(plan.Id)?.Events ?? []).Any(runEvent =>
                runEvent.Kind == WebLookupOfferedEvent && runEvent.StepId == step.Id && runEvent.Attempt == attempt))
        {
            _store.AddEvent(plan.Id, step.Id, attempt, WebLookupOfferedEvent, tier, machine,
                "web_search and web_fetch are offered to the step's model from this round, because its check keeps failing.",
                modelNode: modelMachine, workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
        }
    }

    // Sets what the model is offered and told for this round, and returns the message to send. The prompt providers read the brief
    // and the failure from the data given here. Called inside the same worker and edit check scopes as the call it prepares for.
    private string PrepareAttemptMessage(PlanRecord plan, PlanStep step, int attempt, string? lastFailure, string fileContext,
        bool parallelGroup, string? contextId, string? retryRoute, string? machine, IWorkerWorkspaceSession? worker,
        RoundContext conversation, StepToolActivity activity, bool disputeOffered, bool webOffered)
    {
        bool addStepGuidance = conversation.RepairMessage is null &&
            _stepGuidance && PlanStepGuidance.AppliesTo(step.Files);
        if (addStepGuidance)
        {
            _logger.LogInformation("Step guidance added to step {StepId} of plan {PlanId}", step.Id, plan.Id);
        }

        // The brief is read by the prompt providers, so what a tests step adds to it has to be in the data they get.
        string? stepBrief = IsTestsStep(step) ? PlanTestsStepPrompt.Append(conversation.Brief, plan.Requirements) : conversation.Brief;
        // A brief with the packet shows what the check printed, so the prompt does not print it above the brief as well.
        if (conversation.BriefIsPacket && webOffered)
        {
            stepBrief = $"{WebLookupNote}\n\n{stepBrief}";
        }

        conversation.Session.OfferDispute(disputeOffered);
        conversation.Session.OfferWebLookup(webOffered);
        conversation.Session.TrackActivity(activity);
        // The note about the web tools goes into the failure a new conversation is given, which the prompt and its
        // providers both read (they place their sections by the prompt's own text), and after a follow-up message.
        string? failure = webOffered && lastFailure is not null ? $"{WebLookupNote}\n\n{lastFailure}" : lastFailure;
        conversation.Session.ConfigurePrompt(conversation.RepairMessage is null
            ? new PlanStepPromptData(plan, step, attempt, failure, fileContext, parallelGroup,
                contextId is not null, retryRoute, worker is not null, machine, worker?.Platform,
                stepBrief, _stepGuidance, conversation.BriefIsPacket)
            : null);
        string message = conversation.RepairMessage is { } repair
            ? webOffered ? $"{repair}\n\n{WebLookupNote}" : repair
            : BuildPrompt(plan, step, attempt, failure, fileContext, parallelGroup,
                durableContext: contextId is not null, retryRoute: retryRoute,
                workerWorkspace: worker is not null, workerMachine: machine, workerPlatform: worker?.Platform,
                brief: stepBrief, stepGuidance: _stepGuidance);
        if (conversation.Rewrite)
        {
            conversation.Session.CapAnswer(FileRewrite.AnswerTokens);
        }

        return message;
    }

    // The result of a round the model finished: its reply, the machines it ran on and the work it was given.
    private ModelAttemptResult SucceededAttempt(PlanStep step, StepAgentReply reply, string summary, string? machine, string? modelMachine,
        IWorkerWorkspaceSession? worker, PlanTools.WorkSnapshot? work, bool disputeOffered) =>
        new(step.Id, summary, null, ShouldVerify: true, Workspace: worker, Machine: machine,
            ModelNode: modelMachine ?? ViaNode(summary) ?? _journal?.ActualNode, ToolCalls: reply.ToolCalls,
            EditToolCalled: reply.EditToolCalled, LoopGuardNotes: reply.LoopGuardNotes, WorkBefore: work,
            Blocker: CheckAudit.BlockerFrom(reply),
            Dispute: disputeOffered ? TestDispute.DisputeFrom(reply) : null);
}
