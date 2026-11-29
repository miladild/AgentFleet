namespace AgentFleet;

// What is written down when a model attempt starts and ends, and the result of one that failed.
internal sealed partial class PlanRunner
{
    /// <summary>What the run log says about why this attempt or round starts.</summary>
    private static string AttemptStartDetail(RoundContext conversation, bool continuing, string? retryRoute, string? lastFailure, int attempt)
    {
        return conversation.VerifyOnly
            ? $"Round {conversation.Round}: the corrected test passes the check, so the step is checked again without asking its model."
            : conversation.Rewrite
            ? $"Round {conversation.Round}: the step's files are asked for whole, with what the check printed."
            : continuing
            ? $"Round {conversation.Round}: the output of the failed check goes back into the same conversation."
            : retryRoute ?? (string.IsNullOrWhiteSpace(lastFailure)
                ? string.Empty
                : attempt > 1 ? "Retrying with the previous failure; the requested task tier is unchanged." : "Picking up after the stop, with the last failure.");
    }

    /// <summary>The run log of a model call that answered: how it ended, its timings and whether reading ended it.</summary>
    private void RecordModelEnded(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        RoundContext conversation, string summary, TimeSpan elapsed, string? editCheckNote, StepToolActivity activity)
    {
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.AttemptEnded, tier, modelMachine ?? ViaNode(summary) ?? _journal?.ActualNode,
            $"Model finished after {(int)elapsed.TotalSeconds} s: {Summarize(summary)}{(editCheckNote is null ? string.Empty : " " + editCheckNote)}",
            modelNode: modelMachine ?? ViaNode(summary), workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
        if (activity.DescribeModelCalls() is { } modelTimings)
        {
            _store.AddEvent(plan.Id, step.Id, attempt, ModelTimingsKind, tier, modelMachine ?? ViaNode(summary) ?? _journal?.ActualNode, modelTimings,
                modelNode: modelMachine ?? ViaNode(summary), workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
        }

        if (activity.EndedForReads)
        {
            _store.AddEvent(plan.Id, step.Id, attempt, ReadBudgetKind, tier, modelMachine ?? ViaNode(summary),
                $"The round was ended after {_harness.EndAfterReads} read calls in a row without an edit.",
                modelNode: modelMachine ?? ViaNode(summary), workspaceNode: machine, rung: conversation.Rung, round: conversation.Round);
        }
    }
}
