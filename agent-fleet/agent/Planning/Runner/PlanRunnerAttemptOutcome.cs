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
}
