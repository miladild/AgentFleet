namespace AgentFleet;

/// <summary>
/// The steps of one model attempt that run before the model is called or after its reply. AttemptRun keeps the worker staging,
/// the ambient scopes, the catch blocks and the finally block, because they share the state they assign.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    /// <summary>The run-log kind of the note that a reply wrote a tool call out as text and the model was asked once more.</summary>
    internal const string WrittenOutCallEvent = "written-out-call";

    /// <summary>The run-log kind of the line that says which files a whole-file rewrite wrote, and which it left out.</summary>
    internal const string FileRewriteEvent = "file-rewrite";

    private sealed partial class AttemptRun
    {
        // The result of a round the model finished: its reply, the machines it ran on and the work it was given.
        private ModelAttemptResult SucceededAttempt(StepAgentReply reply, string summary, bool disputeOffered) =>
            new(_step.Id, summary, null, ShouldVerify: true, Workspace: _stage.Worker, Machine: _machine,
                ModelNode: _modelMachine ?? RunText.ViaNode(summary) ?? _services.Journal?.ActualNode, ToolCalls: reply.ToolCalls,
                EditToolCalled: reply.EditToolCalled, LoopGuardNotes: reply.LoopGuardNotes, WorkBefore: _stage.Work,
                Blocker: CheckAudit.BlockerFrom(reply),
                Dispute: disputeOffered ? TestDispute.DisputeFrom(reply) : null);
    }
}
