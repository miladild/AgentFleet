namespace AgentFleet;

/// <summary>
/// What changed since the round before, as the repair messages list it for the model: the failing names that moved and
/// the files the round changed.
/// </summary>
internal static partial class RepairMessages
{
    /// <summary>
    /// What changed since the round before, in the order the model is told it. A round that was undone is described by its own
    /// sentence instead, so nothing is listed for it.
    /// </summary>
    private static List<string> ChangesSinceLastRound(
        IReadOnlyList<string> previousFailing,
        IReadOnlyList<string> currentFailing,
        bool sameOutput,
        IReadOnlyList<string>? changedFiles,
        RollbackNote? rollback)
    {
        var changes = new List<string>();
        if (rollback is not null)
        {
            return changes;
        }

        changes.AddRange(FailureChanges(previousFailing, currentFailing, sameOutput));
        if (changedFiles is not null)
        {
            changes.Add(changedFiles.Count == 0
                ? "you changed no file in the last round, so nothing could have changed the result"
                : $"files you changed in the last round: {List(changedFiles)}");
        }

        return changes;
    }

    /// <summary>How the failing names moved since the round before; when nothing fails, whether the output stayed the same.</summary>
    private static List<string> FailureChanges(IReadOnlyList<string> previousFailing, IReadOnlyList<string> currentFailing, bool sameOutput)
    {
        var changes = new List<string>();
        if (currentFailing.Count == 0)
        {
            if (sameOutput)
            {
                changes.Add("the check printed the same as after the round before");
            }

            return changes;
        }

        if (previousFailing.Count == 0)
        {
            changes.Add($"failing: {List(currentFailing)}");
            return changes;
        }

        string[] fixedNow = previousFailing.Except(currentFailing, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] added = currentFailing.Except(previousFailing, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] still = currentFailing.Intersect(previousFailing, StringComparer.OrdinalIgnoreCase).ToArray();
        if (fixedNow.Length > 0) changes.Add($"fixed since the round before: {List(fixedNow)}");
        if (added.Length > 0) changes.Add($"new failures: {List(added)}");
        if (still.Length > 0) changes.Add($"still failing: {List(still)}");
        return changes;
    }

    private static string RollbackSentence(RollbackNote rollback)
    {
        string broke = rollback.NewFailures.Count > 0 ? $" It broke: {List(rollback.NewFailures)}." : string.Empty;
        string files = rollback.Restored.Count > 0 ? $" ({List(rollback.Restored)})" : string.Empty;
        return $"Round {rollback.Worse.Round} made the check worse, so the fleet undid it: it left {rollback.Worse.Score.Describe()} where round " +
               $"{rollback.Best.Round} had {rollback.Best.Score.Describe()}.{broke} The files are back as they were after round {rollback.Best.Round}{files}, " +
               "so they are not as you left them: read them again before you edit. Do not repeat that change. The output above is the check's " +
               "result for this state: fix what is still failing in another way.";
    }
}
