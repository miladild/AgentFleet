using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The fixed rules of the rewrite rung (see PlanRunner's rewrite part): which project paths a whole-file rewrite may write,
/// which files a step does not list but needs to see, the size limits, and when the rung kept changing the same file.
/// Nothing here reads runner state.
/// </summary>
internal static partial class RewriteFileRules
{
    /// <summary>The most files one whole-file rewrite may write in a single reply.</summary>
    internal const int MaxRewriteFiles = 8;
    private const long MaxRewriteFileBytes = 200_000;

    /// <summary>The full path of a file the step lists, or null when it is not a path inside the project.</summary>
    internal static string? RewritePath(string root, string listed)
    {
        string normal = FileRewrite.Normalize(listed);
        if (normal.Length == 0 || normal.EndsWith('/') || Path.IsPathRooted(normal) || normal.Split('/').Contains(".."))
        {
            return null;
        }

        string full = Path.GetFullPath(Path.Combine(root, normal));
        return LinkedPaths.HasLinkedPathComponent(Path.GetFullPath(root), full) ? null : full;
    }

    /// <summary>The most characters of the files shown to a model that may only read them.</summary>
    internal const int MaxReadOnlyCharacters = 12_000;

    // A relative module specifier of a JavaScript or TypeScript import, export-from, require or dynamic import.
    [GeneratedRegex(@"(?:\bfrom\s*|\brequire\s*\(\s*|\bimport\s*\(\s*|^\s*import\s+)['""](\.{1,2}/[^'""\r\n]+)['""]", RegexOptions.Multiline)]
    private static partial Regex RelativeImport();

    private static readonly string[] ModuleEndings = ["", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", "/index.ts", "/index.js"];

    /// <summary>The project files that the given files import by a relative path, as project-relative paths, in the order they are named.</summary>
    internal static IEnumerable<string> Imported(string root, IReadOnlyList<RewriteFile> files)
    {
        string fullRoot = Path.GetFullPath(root);
        foreach (RewriteFile file in files.Where(file => file.Text is not null))
        {
            string folder = Path.GetDirectoryName(Path.Combine(fullRoot, file.Path)) ?? fullRoot;
            foreach (Match match in RelativeImport().Matches(file.Text!))
            {
                string target = Path.GetFullPath(Path.Combine(folder, match.Groups[1].Value));
                // A TypeScript module may be imported with the .js ending it will have once built.
                IEnumerable<string> candidates = ModuleEndings.Select(ending => target + ending);
                if (target.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                {
                    candidates = candidates.Append(target[..^3] + ".ts");
                }

                if (candidates.FirstOrDefault(File.Exists) is { } found &&
                    found.StartsWith(Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    yield return Path.GetRelativePath(fullRoot, found).Replace('\\', '/');
                }
            }
        }
    }

    private const int SameFileRounds = 3;

    /// <summary>How the rewrite event says that a reply wrote no file.</summary>
    internal const string NothingWrittenText = "The reply held no whole file of this step to write.";

    /// <summary>The note after a file name whose offered text is the one the step already holds, so nothing was written.</summary>
    internal const string UnchangedMarker = "(Unchanged:";

    /// <summary>The one sentence of the next request after a reply that changed nothing.</summary>
    internal const string UnchangedNote = "Your last reply gave the file back exactly as it is and changed nothing; a change is needed to make the check pass.";

    /// <summary>Rewrite rounds whose reply gave back only files exactly as the step already holds them, after which the stage ends (see <see cref="UnchangedWindow"/>).</summary>
    internal const int UnchangedRoundsToGiveUp = 2;

    /// <summary>The note after a file name that the step does not list and so was not written.</summary>
    internal const string NotAStepFileText = "(not a file of this step)";

    /// <summary>Rewrite rounds in a row that offered files and had every one refused because the step does not list it.</summary>
    internal const int RefusedRoundsToGiveUp = 2;

    /// <summary>
    /// How many of the latest rewrite rounds of the current attempt, counted back from the newest, wrote nothing because every file the
    /// reply offered is one the step does not list. A reply with no file at all, a round that wrote a file and a failed write do not count.
    /// </summary>
    internal static int RefusedRounds(IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] rewrites = [.. events.Where(runEvent => runEvent.Kind == ModelAttemptRunner.FileRewriteEvent)];
        int count = 0;
        for (int index = rewrites.Length - 1; index >= 0 && rewrites[index].Attempt == rewrites[^1].Attempt; index--)
        {
            string text = rewrites[index].Detail ?? string.Empty;
            if (!text.StartsWith(NothingWrittenText, StringComparison.Ordinal) || !text.Contains(NotAStepFileText, StringComparison.Ordinal))
            {
                break;
            }

            count++;
        }

        return count;
    }

    /// <summary>
    /// How many of the latest rewrite rounds of the current attempt, counted back from the newest, gave the file back unchanged (the same text, nothing written).
    /// A round that wrote a file, offered only unlisted files or held no file does not count and ends the run.
    /// </summary>
    internal static int UnchangedRounds(IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] rewrites = [.. events.Where(runEvent => runEvent.Kind == ModelAttemptRunner.FileRewriteEvent)];
        int count = 0;
        for (int index = rewrites.Length - 1; index >= 0 && rewrites[index].Attempt == rewrites[^1].Attempt; index--)
        {
            string text = rewrites[index].Detail ?? string.Empty;
            if (!text.StartsWith(NothingWrittenText, StringComparison.Ordinal) || !text.Contains(UnchangedMarker, StringComparison.Ordinal) ||
                text.Contains(NotAStepFileText, StringComparison.Ordinal))
            {
                break;
            }

            count++;
        }

        return count;
    }

    /// <summary>How many of the latest rewrite rounds of a step are looked at for rounds that gave a file back unchanged.</summary>
    internal const int UnchangedWindow = 4;

    /// <summary>
    /// How many of the latest <see cref="UnchangedWindow"/> rewrite rounds of the step gave the file back unchanged, whatever attempt
    /// each belongs to (a stop of the repeated-run watch opens a new attempt but the file is still the same). Unlike
    /// <see cref="UnchangedRounds"/> the rounds need not follow each other: a model that alternates between a changed and an unchanged
    /// reply is counted too.
    /// </summary>
    internal static int UnchangedInWindow(IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] rewrites = [.. events.Where(runEvent => runEvent.Kind == ModelAttemptRunner.FileRewriteEvent)];
        if (rewrites.Length == 0)
        {
            return 0;
        }

        return rewrites.TakeLast(UnchangedWindow).Count(runEvent => IsUnchangedReply(runEvent.Detail ?? string.Empty));
    }

    private static bool IsUnchangedReply(string text) =>
        text.StartsWith(NothingWrittenText, StringComparison.Ordinal) && text.Contains(UnchangedMarker, StringComparison.Ordinal) &&
        !text.Contains(NotAStepFileText, StringComparison.Ordinal);

    /// <summary>Rewrite rounds in a row that leave the check failing with the same failure, after which the stage ends.</summary>
    internal const int SameFailureRoundsToGiveUp = 2;

    /// <summary>
    /// True when the last two rewrite rounds of the step, in the same attempt or in consecutive ones, each wrote a file of the step and the
    /// check failed the same way after both (the same failure signature the ladder uses). A reply that held no file at all never counts:
    /// it is asked again.
    /// </summary>
    internal static bool SameFailureTwice(IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] rewrites = [.. events.Where(runEvent => runEvent.Kind == ModelAttemptRunner.FileRewriteEvent).TakeLast(SameFailureRoundsToGiveUp)];
        if (rewrites.Length < SameFailureRoundsToGiveUp || rewrites.Any(runEvent => OfferedNoFile(runEvent.Detail ?? string.Empty)))
        {
            return false;
        }

        PlanRunEvent[] rounds = [.. events.Where(RepairLadder.IsVerdictRound).TakeLast(SameFailureRoundsToGiveUp)];
        return rounds.Length == SameFailureRoundsToGiveUp && rounds.All(round => round.Rung == RepairLadder.FreshRung) &&
            !string.IsNullOrWhiteSpace(rounds[0].FailureSignature) &&
            string.Equals(rounds[0].FailureSignature, rounds[1].FailureSignature, StringComparison.Ordinal);
    }

    // Only a round that wrote a file is a try at the step's files: a reply with no file, one whose files the step does not list, and
    // one that gave the file back unchanged left the code as it was, so the check's failure says nothing new about the model's try.
    private static bool OfferedNoFile(string text) => !text.StartsWith("Rewrote ", StringComparison.Ordinal);

    /// <summary>
    /// Why the rewrite rung should end now, in plain words, or null when it should be asked again: files the step does not list in
    /// two rounds in a row, a file given back unchanged in two of the last four rounds, or the same failure after two rounds in a row.
    /// </summary>
    internal static string? EarlyEndReason(IReadOnlyList<PlanRunEvent> events)
    {
        if (RefusedRounds(events) >= RefusedRoundsToGiveUp)
        {
            return $"it offered only files this step may not write in {RefusedRoundsToGiveUp} rounds in a row";
        }

        if (UnchangedInWindow(events) >= UnchangedRoundsToGiveUp)
        {
            return $"it gave a file back unchanged in {UnchangedRoundsToGiveUp} of its last {UnchangedWindow} rounds";
        }

        return SameFailureTwice(events)
            ? $"{SameFailureRoundsToGiveUp} rounds in a row left the check failing with the same failure"
            : null;
    }

    /// <summary>True when two file texts are the same after line endings are unified and trailing whitespace is dropped.</summary>
    internal static bool SameText(string? current, string? offered) =>
        current is not null && offered is not null && Canonical(current) == Canonical(offered);

    private static string Canonical(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.TrimEnd())).TrimEnd();

    /// <summary>The one file that the last rounds of the rewrite rung changed, when they all changed only it and the check got no better.</summary>
    internal static string? OnlyRewritten(IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] last = [.. events.Where(runEvent => RepairLadder.IsVerdictRound(runEvent) && runEvent.Rung == RepairLadder.FreshRung).TakeLast(SameFileRounds)];
        if (last.Length < SameFileRounds || last.Any(round => round.ChangedFiles is not { Count: 1 }) ||
            last.Select(round => round.ChangedFiles![0]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
        {
            return null;
        }

        return RepairLadder.Improved(RepairLadder.FailingCount(last[^1]), RepairLadder.FailingCount(last[0])) ? null : last[0].ChangedFiles![0];
    }

    /// <summary>The text of a file for a rewrite, or null when there is no such file, it is over the size limit or it cannot be read.</summary>
    internal static string? ReadRewriteFile(string? full)
    {
        try
        {
            return full is not null && File.Exists(full) && new FileInfo(full).Length <= MaxRewriteFileBytes ? File.ReadAllText(full) : null;
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }
}
