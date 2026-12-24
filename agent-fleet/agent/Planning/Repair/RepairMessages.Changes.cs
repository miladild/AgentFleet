namespace AgentFleet;

/// <summary>
/// What changed since the round before, as the repair messages list it for the model: the failing names that moved and
/// the files the round changed.
/// </summary>
internal static partial class RepairMessages
{
    private const int MaxBrokenListed = 20;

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

        string[] fixedNow = [.. previousFailing.Except(currentFailing, StringComparer.OrdinalIgnoreCase)];
        string[] added = [.. currentFailing.Except(previousFailing, StringComparer.OrdinalIgnoreCase)];
        string[] still = [.. currentFailing.Intersect(previousFailing, StringComparer.OrdinalIgnoreCase)];
        if (fixedNow.Length > 0) changes.Add($"fixed since the round before: {List(fixedNow)}");
        if (added.Length > 0) changes.Add($"new failures: {List(added)}");
        if (still.Length > 0) changes.Add($"still failing: {List(still)}");
        return changes;
    }

    /// <summary>
    /// Names the tests that passed before the step's changes and fail now. It is said before the check's output, which does not tell
    /// them from the new tests that still have to be made to pass.
    /// </summary>
    /// <param name="brokenTests">The names of the tests.</param>
    /// <param name="undone">Whether the round that broke them was undone.</param>
    internal static string BrokenTestsNote(IReadOnlyList<string> brokenTests, bool undone = false)
    {
        string names = string.Join("\n", brokenTests.Take(MaxBrokenListed).Select(name => $"- {name}"));
        string more = brokenTests.Count > MaxBrokenListed ? $"\n- and {brokenTests.Count - MaxBrokenListed} more" : string.Empty;
        return undone
            ? $"These tests passed before your change and failed after it, so the change was undone:\n{names}{more}\n" +
              "Do the step's work in a way that keeps them passing."
            : $"These tests passed before your change and fail now:\n{names}{more}\n" +
              "Make them pass again first: new tests that pass do not make up for old ones that broke.";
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
