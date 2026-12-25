using System.Text;

namespace AgentFleet;

/// <summary>
/// The brief a fresh conversation is given about the rounds before it, built from the step's run-log events, so the new
/// conversation does not start blind.
/// </summary>
internal static partial class RepairMessages
{
    private const int MaxSaidCharacters = 160;

    /// <summary>
    /// What a fresh conversation is told about the rounds before it, from the step's events (oldest first, since the user
    /// last approved a retry): which machine worked, what it changed, what the check then said, and in its own words what it
    /// thought it had done. Empty when no round has run.
    /// </summary>
    public static string Brief(IReadOnlyList<PlanRunEvent> stepEvents, int mostRounds = BriefRounds)
    {
        PlanRunEvent[] all = [.. stepEvents.Where(RepairRungs.IsVerdictRound)];
        PlanRunEvent[] rounds = [.. all.TakeLast(mostRounds)];
        if (rounds.Length == 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        text.AppendLine("A conversation before this one worked on this step and did not get its check passing. What it tried, oldest first:");
        int number = all.Length - rounds.Length;
        foreach (PlanRunEvent round in rounds)
        {
            number++;
            string machine = round.ModelNode ?? round.Node ?? "a machine";
            string undone = WasUndone(stepEvents, round)
                ? " It left the step worse than the best round before it, so it was undone."
                : string.Empty;
            text.AppendLine($"- Round {number} on {machine}: {FilesPhrase(round)}; {ResultPhrase(stepEvents, round)}.{Said(stepEvents, round)}{undone}");
        }

        List<string> touched = TouchedFiles(rounds);
        if (touched.Count > 0)
        {
            text.AppendLine($"Files changed so far: {List(touched)}.");
        }

        if (OnlyCodeChangedWhileTheSameTestsFailed(rounds))
        {
            text.AppendLine("In the last 3 rounds only code changed and the same tests still fail. Do not change the code a fourth time before you check the test: " +
                            "a test you wrote in this step may be the wrong part (it asks for more than the step's text says, or contradicts what the older tests keep). " +
                            "If so, change the test, not the code.");
        }

        text.AppendLine("Find the root cause first, then fix it. Do not repeat an approach that already failed: read the failing test or check and the code it exercises before you edit anything.");
        return text.ToString();
    }

    /// <summary>
    /// One short line per earlier round of the step, oldest first, for the packet's list of what was tried: the files it
    /// changed, what the check then failed on, and whether the runner undid it. Empty when no round has run.
    /// </summary>
    public static IReadOnlyList<string> TriedLines(IReadOnlyList<PlanRunEvent> stepEvents)
    {
        PlanRunEvent[] all = [.. stepEvents.Where(RepairRungs.IsVerdictRound)];
        var lines = new List<string>();
        for (int index = 0; index < all.Length; index++)
        {
            PlanRunEvent round = all[index];
            string undone = WasUndone(stepEvents, round) ? "; it was undone" : string.Empty;
            lines.Add($"round {index + 1} {FilesPhrase(round)}; {ResultPhrase(stepEvents, round)}{undone}");
        }

        return lines;
    }

    /// <summary>What a round changed, in words: its files, or a count when they are not named.</summary>
    private static string FilesPhrase(PlanRunEvent round) =>
        round.ChangedFiles is { Count: > 0 }
            ? $"changed {List(round.ChangedFiles)}"
            : round.FilesChanged is > 0 ? $"changed {round.FilesChanged} file(s)" : "changed no file";

    /// <summary>What the check said after a round: the failing names it printed, only that it failed, or that it passed and the step was refused.</summary>
    private static string ResultPhrase(IReadOnlyList<PlanRunEvent> stepEvents, PlanRunEvent round)
    {
        PlanRunEvent? verdict = stepEvents.SkipWhile(runEvent => !ReferenceEquals(runEvent, round))
            .FirstOrDefault(runEvent => runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed);
        if (RefusedAfterPass(verdict?.Detail))
        {
            return "the check passed, but the step was not accepted";
        }

        IReadOnlyList<string> names = FailingNames(round.FailureSignature);
        return names.Count > 0 ? $"the check then failed on {List(names)}" : "the check then failed";
    }

    /// <summary>True when the runner undid this round (a rolled-back event for the same attempt, rung and round).</summary>
    private static bool WasUndone(IReadOnlyList<PlanRunEvent> stepEvents, PlanRunEvent round) =>
        stepEvents.Any(runEvent => runEvent.Kind == RunEventKind.RoundRolledBack &&
            string.Equals(runEvent.FailureClass, "RolledBack", StringComparison.Ordinal) &&
            runEvent.Attempt == round.Attempt && runEvent.Rung == round.Rung && runEvent.Round == round.Round);

    /// <summary>Every file the rounds changed, once each, in the order they were first changed.</summary>
    private static List<string> TouchedFiles(IEnumerable<PlanRunEvent> rounds)
    {
        var touched = new List<string>();
        foreach (PlanRunEvent round in rounds)
        {
            if (round.ChangedFiles is not null)
            {
                touched.AddRange(round.ChangedFiles.Where(file => !touched.Contains(file, StringComparer.OrdinalIgnoreCase)));
            }
        }

        return touched;
    }

    // Three rounds with the same failures, no round of the conversation having touched a test file and at least two having changed something.
    // Measured: workers bent the code through ten and more rounds to satisfy a wrong assertion they had written themselves.
    private static bool OnlyCodeChangedWhileTheSameTestsFailed(PlanRunEvent[] rounds)
    {
        if (rounds.Length < 3 || rounds.Any(round => round.ChangedFiles?.Any(TestPaths.IsTestPath) == true))
        {
            return false;
        }

        PlanRunEvent[] last = rounds[^3..];
        return last.All(round => round.FailureSignature is { Length: > 0 } signature && signature == last[0].FailureSignature) &&
               last.Count(round => round.ChangedFiles is { Count: > 0 }) >= 2;
    }

    // The model's own summary of the round, from the attempt-ended event of the same round.
    private static string Said(IReadOnlyList<PlanRunEvent> events, PlanRunEvent round)
    {
        PlanRunEvent? ended = events.LastOrDefault(runEvent => runEvent.Kind == RunEventKind.AttemptEnded &&
            runEvent.Attempt == round.Attempt && runEvent.Round == round.Round && runEvent.Rung == round.Rung);
        if (ended is null)
        {
            return string.Empty;
        }

        string detail = ended.Detail;
        int colon = detail.IndexOf(": ", StringComparison.Ordinal);
        string summary = (colon >= 0 && detail.StartsWith("Model finished after", StringComparison.Ordinal) ? detail[(colon + 2)..] : detail)
            .Replace('\n', ' ').Trim();
        if (summary.Length == 0)
        {
            return string.Empty;
        }

        return summary.Length > MaxSaidCharacters
            ? $" It said: \"{summary[..MaxSaidCharacters].TrimEnd()}...\""
            : $" It said: \"{summary}\"";
    }
}
