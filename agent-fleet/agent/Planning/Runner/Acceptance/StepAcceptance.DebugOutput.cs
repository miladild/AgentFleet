using System.Text;

namespace AgentFleet;

/// <summary>
/// A passing check does not accept a step whose changed files still print debugging output: a print or log call that names the
/// uppercase word DEBUG, or a debugger statement, left behind after it was used to find a bug. A console.log or print call the step
/// added to a file that existed before it counts too, unless the step's own text asks for logging or printing. The worker gets one extra round in
/// the same conversation to remove those lines, once per attempt. After that round the step is accepted even if lines remain, and
/// the step-done note names them.
/// </summary>
internal sealed partial class StepAcceptance
{
    /// <summary>The run-log kind of the one extra round a passing step is given for the debugging output it left.</summary>
    private const string DebugOutputRoundKind = "debug-output";

    /// <summary>A line of a changed file that prints debugging output: its file (relative, forward slashes), its number and its text.</summary>
    internal sealed record DebugLine(string File, int Number, string Text);

    /// <summary>The debugging lines found in one changed file, and whether its earlier version was missing, so its print calls went unjudged.</summary>
    private sealed record FileDebugScan(IReadOnlyList<DebugLine> Lines, bool BaselineMissing);

    /// <summary>
    /// The lines in the files a step changed that print debugging output. Test files, documentation, lock and generated files and
    /// dependency folders are not read; a file that cannot be read is skipped. Empty when the rule does not apply: the tests step of
    /// test-first mode and a plan without a project folder. The final check of a longer plan is not exempt, because that is where
    /// such lines were found.
    /// </summary>
    private async Task<IReadOnlyList<DebugLine>> DebugOutputLinesAsync(PlanRecord plan, PlanStep step, int attempt,
        IReadOnlyList<string> changedFiles, CancellationToken cancellationToken)
    {
        if (_options.IsTestFirstTestsStep(step) || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return [];
        }

        var found = new List<DebugLine>();
        var withoutBaseline = new List<string>();
        foreach (string file in changedFiles.Where(IsScannedForDebugOutput).Take(DebugOutputRules.DebugScanFiles))
        {
            FileDebugScan scan = await ScanFileAsync(plan, step, file, cancellationToken);
            found.AddRange(scan.Lines);
            if (scan.BaselineMissing && !withoutBaseline.Contains(file))
            {
                withoutBaseline.Add(file);
            }
        }

        if (withoutBaseline.Count > 0)
        {
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, attempt, null, DebugBaselineMissingKind, $"The step's earlier version of {string.Join(", ", withoutBaseline.Take(DebugOutputRules.DebugLinesShown))} could not be found, so print calls added there were not checked."));
        }

        return found;
    }

    // Test, documentation, lock and generated files and dependency folders are not read for debugging output.
    private static bool IsScannedForDebugOutput(string file) =>
        !TestPaths.IsTestPath(file) && !DebugOutputRules.DocumentExtensions.Contains(Path.GetExtension(file)) &&
        !RepairLadder.IsIncidentalFile(file) && !UnlistedFileRules.IsFleetOrDependencyPath(file);

    // The debugging lines of one changed file: the DEBUG and debugger lines, and the print calls that the step added.
    private async Task<FileDebugScan> ScanFileAsync(PlanRecord plan, PlanStep step, string file, CancellationToken cancellationToken)
    {
        string? text = TryReadStart(plan, file);
        if (text is null)
        {
            return new FileDebugScan([], BaselineMissing: false);
        }

        // A print call the step added to a file that existed before it counts too, unless the step asks for logging or printing.
        bool newPrints = _options.Harness.EnableNewPrintCheck && !DebugOutputRules.StepAsksForLogging(step);
        var lines = new List<DebugLine>();
        bool baselineMissing = false;
        DebugBaseline? baseline = null;
        string[] fileLines = text.Split('\n');
        for (int index = 0; index < fileLines.Length; index++)
        {
            string trimmed = fileLines[index].Trim();
            if (DebugOutputRules.DebugCallLine.IsMatch(trimmed) || trimmed is "debugger;" or "debugger")
            {
                lines.Add(new DebugLine(file, index + 1, trimmed));
            }
            else if (newPrints && DebugOutputRules.NewPrintCall.IsMatch(trimmed))
            {
                baseline ??= await DebugBaselineAsync(plan, step, file, cancellationToken);
                if (baseline.Lines is null)
                {
                    // A file the step created has no earlier version to judge its calls against; a file whose earlier version
                    // cannot be found is left to the DEBUG rule above, and the run log says so.
                    baselineMissing |= !baseline.CreatedByStep;
                }
                else if (!baseline.Lines.Contains(trimmed))
                {
                    lines.Add(new DebugLine(file, index + 1, trimmed));
                }
            }
        }

        return new FileDebugScan(lines, baselineMissing);
    }

    // The start of a changed file's text, or null when the file cannot be read.
    private static string? TryReadStart(PlanRecord plan, string file)
    {
        try
        {
            return DebugOutputRules.ReadStart(Path.Combine(plan.WorkingDirectory!, file));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The run-log kind written when a changed file's earlier version could not be found for the print-call check.</summary>
    private const string DebugBaselineMissingKind = "debug-output-baseline-missing";

    /// <param name="Lines">The trimmed lines of the file as the step found it; null when that is not known.</param>
    /// <param name="CreatedByStep">The file did not exist when the step began.</param>
    private sealed record DebugBaseline(HashSet<string>? Lines, bool CreatedByStep);

    // What the file looked like when the step began: the text held at the start for a file the step lists, the work snapshot's copy for
    // a file that was already changed then, and the commit's copy for any other (git says a file the snapshot lacks was unchanged).
    private async Task<DebugBaseline> DebugBaselineAsync(PlanRecord plan, PlanStep step, string file, CancellationToken cancellationToken)
    {
        string full = Path.GetFullPath(Path.Combine(plan.WorkingDirectory!, file));
        if (_baselines.FilesAtStart(plan, step) is { } before && !before.Contains(full))
        {
            return new DebugBaseline(null, CreatedByStep: true);
        }

        string? text = null;
        if (_baselines.ContentAtStart(plan, step) is { } atStart && atStart.TryGetValue(full, out string? held))
        {
            text = held;
        }
        else if (_baselines.WorkSnapshotAt(plan, step) is { } snapshot)
        {
            text = snapshot.Files.TryGetValue(full, out byte[]? bytes)
                ? Encoding.UTF8.GetString(bytes)
                : snapshot.Uncaptured.Contains(full) ? null : await _tools.ReadAtCommitAsync(plan, snapshot.Head, file.Replace('\\', '/'), cancellationToken);
        }

        return new DebugBaseline(text?.Split('\n').Select(line => line.Trim()).ToHashSet(StringComparer.Ordinal), CreatedByStep: false);
    }

    /// <summary>Whether the extra round for debugging output already ran in this attempt.</summary>
    private bool DebugRoundGiven(PlanRecord plan, PlanStep step, int attempt) => _store.RoundWritten(plan.Id, step.Id, attempt, DebugOutputRoundKind);

    /// <summary>The file and line references, as the run log and the step-done note show them: the first few, then how many more.</summary>
    private static string DebugLocations(IReadOnlyList<DebugLine> lines)
    {
        string shown = string.Join(", ", lines.Take(DebugOutputRules.DebugLinesShown).Select(line => $"{line.File}:{line.Number}"));
        int more = lines.Count - DebugOutputRules.DebugLinesShown;
        return more > 0 ? $"{shown}, and {more} more" : shown;
    }

    /// <summary>What the worker is told when a passing check is not taken as the step done yet, because of debugging output.</summary>
    private static string DebugOutputMessage(IReadOnlyList<DebugLine> lines)
    {
        string shown = string.Join("; ", lines.Take(DebugOutputRules.DebugLinesShown).Select(line => $"{line.File}:{line.Number} {DebugOutputRules.ShortenedText(line.Text)}"));
        int more = lines.Count - DebugOutputRules.DebugLinesShown;
        string list = more > 0 ? $"{shown}; and {more} more" : shown;
        return $"The check passed, but these lines print debugging output: {list}. " +
            "Remove them with edit_file; keep logging that the step itself asks for.";
    }
}
