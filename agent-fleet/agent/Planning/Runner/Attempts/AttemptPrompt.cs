namespace AgentFleet;

/// <summary>What the prompt of one model round is built from: the step, the conversation, and where the round runs.</summary>
/// <param name="Plan">The plan the attempt belongs to, as the store holds it.</param>
/// <param name="Step">The step the attempt works on.</param>
/// <param name="Attempt">The attempt's number.</param>
/// <param name="Conversation">The conversation the round belongs to, with its brief and repair message.</param>
/// <param name="LastFailure">The failure the previous attempt ended with, when there was one.</param>
/// <param name="FileContext">The step's file text for the first message of a conversation, or empty.</param>
/// <param name="Worker">The worker workspace the step runs in, or null when it runs on the hub.</param>
/// <param name="Machine">The machine of the workspace.</param>
/// <param name="RetryRoute">The note about a workspace that moved on a retry.</param>
/// <param name="ParallelGroup">Whether the step runs in a parallel group.</param>
/// <param name="HasContext">Whether the plan has a durable context for the step's model.</param>
/// <param name="Activity">The tool activity the session reports to.</param>
internal sealed record AttemptPromptInput(PlanRecord Plan, PlanStep Step, int Attempt, RoundContext Conversation, string? LastFailure, string FileContext,
    IWorkerWorkspaceSession? Worker, string? Machine, string? RetryRoute, bool ParallelGroup, bool HasContext, StepToolActivity Activity);

/// <summary>
/// What a model round is offered and told: the web tools and their note, the dispute tool, the prompt data the providers read,
/// and the message to send.
/// </summary>
internal sealed class AttemptPrompt
{
    private readonly FleetPlanStore _store;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;

    /// <summary>Makes the prompt builder of an attempt. It reads the run log in <paramref name="store"/> for the web-lookup decisions.</summary>
    public AttemptPrompt(FleetPlanStore store, ILogger logger, PlanRunnerOptions options)
    {
        _store = store;
        _logger = logger;
        _options = options;
    }

    /// <summary>
    /// Whether a step's model is offered the web tools: every ordinary step when the setting is on, from its first model call to its
    /// last. The offered tool list is part of the start of every request, and a list that changed part-way through a step made the
    /// server read the whole prompt again, so it is the same for every call of the step.
    /// </summary>
    public bool WebLookupOffered(PlanStep step) =>
        _options.Harness.EnableWebLookup && !_options.IsTestFirstTestsStep(step);

    /// <summary>
    /// Whether the step is told to look things up: its check has failed the set number of times in this run, retries included. The
    /// owner wanted a stuck step to look things up rather than rely on what the model knows; a step that is going well gets no note.
    /// </summary>
    public bool WebLookupAdvised(PlanRecord plan, PlanStep step) =>
        WebLookupOffered(step) &&
        (_store.Get(plan.Id)?.Events ?? []).Count(runEvent => runEvent.StepId == step.Id &&
            runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed) >= _options.Harness.WebLookupAfterFailures;

    /// <summary>Logs once per attempt that the web tools are offered to the step's model from this round.</summary>
    public void RecordWebLookupOffered(PlanRecord plan, PlanStep step, int attempt, StepEventScope at, string? node)
    {
        if (!(_store.Get(plan.Id)?.Events ?? []).Any(runEvent =>
                runEvent.Kind == ModelAttemptRunner.WebLookupOfferedEvent && runEvent.StepId == step.Id && runEvent.Attempt == attempt))
        {
            _store.AddEvent(at.PlanId, at.Event(ModelAttemptRunner.WebLookupOfferedEvent,
                    "web_search and web_fetch are offered to the step's model from this round, because its check keeps failing.")
                with { Node = node });
        }
    }

    /// <summary>
    /// Sets what the model is offered and told for this round, and returns the message to send. The prompt providers read the brief
    /// and the failure from the data given here. Called inside the same worker and edit check scopes as the call it prepares for.
    /// </summary>
    public string Prepare(AttemptPromptInput input, bool disputeOffered, bool webOffered, bool webAdvised)
    {
        (PlanRecord plan, PlanStep step, RoundContext conversation) = (input.Plan, input.Step, input.Conversation);
        bool addStepGuidance = conversation.RepairMessage is null &&
            _options.StepGuidance && PlanStepGuidance.AppliesTo(step.Files);
        if (addStepGuidance)
        {
            _logger.LogInformation("Step guidance added to step {StepId} of plan {PlanId}", step.Id, plan.Id);
        }

        // The brief is read by the prompt providers, so what a tests step adds to it has to be in the data they get.
        string? stepBrief = _options.IsTestFirstTestsStep(step) ? PlanTestsStepPrompt.Append(conversation.Brief, plan.Requirements) : conversation.Brief;
        // A brief with the packet shows what the check printed, so the prompt does not print it above the brief as well.
        if (conversation.BriefIsPacket && webAdvised)
        {
            stepBrief = $"{ModelAttemptRunner.WebLookupNote}\n\n{stepBrief}";
        }

        conversation.Session.OfferDispute(disputeOffered);
        conversation.Session.OfferWebLookup(webOffered);
        conversation.Session.TrackActivity(input.Activity);
        // The note about the web tools goes into the failure a new conversation is given, which the prompt and its
        // providers both read (they place their sections by the prompt's own text), and after a follow-up message.
        string? failure = webAdvised && input.LastFailure is not null ? $"{ModelAttemptRunner.WebLookupNote}\n\n{input.LastFailure}" : input.LastFailure;
        conversation.Session.ConfigurePrompt(conversation.RepairMessage is null
            ? new PlanStepPromptData(
                new PlanStepTurn(plan, step, input.Attempt, failure, input.FileContext),
                new PlanStepWorker(input.Worker is not null, input.Machine, input.Worker?.Platform),
                new PlanStepRepair(stepBrief, input.RetryRoute, conversation.BriefIsPacket),
                new PlanStepOptions(input.ParallelGroup, input.HasContext, _options.StepGuidance))
            : null);
        string message = conversation.RepairMessage is { } repair
            ? webAdvised ? $"{repair}\n\n{ModelAttemptRunner.WebLookupNote}" : repair
            : PlanStepPromptParts.Create(plan, step, input.ParallelGroup, workerWorkspace: input.Worker is not null, workerMachine: input.Machine).Text;
        if (conversation.Rewrite)
        {
            conversation.Session.CapAnswer(FileRewrite.AnswerTokens);
        }

        return message;
    }
}
