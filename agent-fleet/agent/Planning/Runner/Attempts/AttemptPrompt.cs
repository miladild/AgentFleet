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
/// What a model round is offered and told: the dispute tool, the prompt data the providers read, and the message to send.
/// </summary>
internal sealed class AttemptPrompt
{
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;

    /// <summary>Makes the prompt builder of an attempt.</summary>
    public AttemptPrompt(ILogger logger, PlanRunnerOptions options)
    {
        _logger = logger;
        _options = options;
    }

    /// <summary>
    /// Sets what the model is offered and told for this round, and returns the message to send. The prompt providers read the brief
    /// and the failure from the data given here. Called inside the same worker and edit check scopes as the call it prepares for.
    /// </summary>
    public string Prepare(AttemptPromptInput input, bool disputeOffered)
    {
        (PlanRecord plan, PlanStep step, RoundContext conversation) = (input.Plan, input.Step, input.Conversation);
        bool addStepGuidance = conversation.RepairMessage is null &&
            _options.StepGuidance && PlanStepGuidance.AppliesTo(step.Files);
        if (addStepGuidance)
        {
            _logger.LogInformation("Step guidance added to step {StepId} of plan {PlanId}", step.Id, plan.Id);
        }

        // The brief is read by the prompt providers, so what a tests step adds to it has to be in the data they get.
        string? stepBrief = _options.IsTestFirstTestsStep(step) ? TestsStepBrief(plan, step, conversation) : conversation.Brief;
        conversation.Session.OfferDispute(disputeOffered);
        conversation.Session.TrackActivity(input.Activity);
        conversation.Session.ConfigurePrompt(conversation.RepairMessage is null
            ? new PlanStepPromptData(
                new PlanStepTurn(plan, step, input.Attempt, input.LastFailure, input.FileContext),
                new PlanStepWorker(input.Worker is not null, input.Machine, input.Worker?.Platform),
                new PlanStepRepair(stepBrief, input.RetryRoute, conversation.BriefIsPacket),
                new PlanStepOptions(input.ParallelGroup, input.HasContext, _options.StepGuidance))
            : null);
        string message = conversation.RepairMessage ??
            PlanStepPromptParts.Create(plan, step, input.ParallelGroup, workerWorkspace: input.Worker is not null, workerMachine: input.Machine).Text;
        return message;
    }

    // A script that a test cannot import is named up front, in the first message only: a repair message has its own feedback.
    private static string TestsStepBrief(PlanRecord plan, PlanStep step, RoundContext conversation)
    {
        string brief = PlanTestsStepPrompt.Append(conversation.Brief, plan.Requirements);
        if (conversation.RepairMessage is not null || string.IsNullOrWhiteSpace(plan.WorkingDirectory) ||
            !TestRunnerKind.UsesNodeRunner(plan.WorkingDirectory, step.Verify))
        {
            return brief;
        }

        var project = new ClassicScriptProject(plan.WorkingDirectory, plan.Steps.SelectMany(candidate => candidate.Files), step.Files);
        IEnumerable<string> advice = project.PlannedFiles.Select(file => ClassicScripts.Find(project, file)).OfType<ClassicScript>().Select(ClassicScripts.Advice);
        return string.Join("\n\n", advice.Prepend(brief));
    }
}
