
namespace AgentFleet;

/// <summary>
/// A passing check does not finish a step that lists files and left one of them as it was. That is the usual shape of a step
/// that was only half done: the model edits one of the two files it was asked to change, and a syntax check passes on the
/// project as it is.
/// </summary>
internal sealed partial class StepAcceptance
{
    /// <summary>The run-log kind of the one extra round a passing step is given for the listed files it left untouched.</summary>
    private const string UntouchedRoundKind = "untouched-files";

    /// <summary>
    /// The listed files that the whole step left as they were, when a passing check would otherwise finish it: a path with no
    /// wildcard that is not a folder, and that neither this run's snapshot of the step nor an earlier round recorded as changed.
    /// The run log is read too, because a round before a restart is not in the snapshot this run took.
    /// Empty when the rule does not apply: the tests step of test-first mode, the final check of a longer plan, a step that
    /// lists no such file, a step that changed no file at all, or a project git cannot read. The caller decides what an
    /// untouched file means: the extra round once per attempt, after that the step is sent back (see Written), and
    /// once the send-backs the options allow have run out the step is taken with the files named (see UntouchedSendBacksGiven).
    /// </summary>
    private async Task<IReadOnlyList<string>> UntouchedListedFilesAsync(
        PlanRecord plan, PlanStep step, bool isFinalValidation, CancellationToken cancellationToken)
    {
        if (_options.IsTestFirstTestsStep(step) || (isFinalValidation && plan.Steps.Count > 1) || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return [];
        }

        string root = plan.WorkingDirectory;
        string[] listed = [.. FleetPlanContext.DeclaredPaths(plan, step).Where(path => !FleetPlanContext.IsPattern(path))];
        if (listed.Length == 0 || _baselines.WorkSnapshotAt(plan, step) is not { } start)
        {
            return [];
        }

        PlanRunEvent[] events = [.. (_store.Get(plan.Id)?.Events ?? [])];

        // The start snapshot is the one the fail-first check keeps: the state before the step's first model call, kept across restarts.
        WorkChange since = await _tools.ChangedFilesSinceAsync(plan, start, cancellationToken);
        if (since.After is not { } after)
        {
            return [];
        }

        HashSet<string> changed = ChangedFullPaths(root, step, since.Files, events);

        // A step that changed no file has no partial work to judge: that is the no-change rule's case. A git view that shows no
        // change at all cannot tell a listed file that was left alone from one git does not see.
        if (changed.Count == 0)
        {
            return [];
        }

        // A file too big for the snapshot cannot be told apart from an unchanged one, and a frozen test is put back after each
        // round, so the step is never asked to change it: neither is called untouched.
        HashSet<string> exempt = ExemptFullPaths(plan, root, start.Uncaptured.Concat(after.Uncaptured));
        return [.. UntouchedFileRules.UntouchedListed(listed, changed, exempt).Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))];
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The files the step changed, as the snapshot and the run log of the step show them, as full paths.</summary>
    private static HashSet<string> ChangedFullPaths(string root, PlanStep step, IEnumerable<string> changedSinceStart, PlanRunEvent[] events)
    {
        IEnumerable<string> recorded = events
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.RoundClassified)
            .SelectMany(runEvent => runEvent.ChangedFiles ?? []);
        var changed = new HashSet<string>(PathComparer);
        foreach (string file in changedSinceStart.Concat(recorded))
        {
            changed.Add(Path.GetFullPath(Path.Combine(root, file)));
        }

        return changed;
    }

    /// <summary>The files a passing check may not be asked to change: the ones the snapshots could not capture, and the frozen tests.</summary>
    private static HashSet<string> ExemptFullPaths(PlanRecord plan, string root, IEnumerable<string> uncaptured)
    {
        IEnumerable<string> frozen = (plan.FrozenTests ?? []).SelectMany(set => set.Files)
            .Select(file => Path.GetFullPath(Path.Combine(root, file.Path)));
        return new HashSet<string>(uncaptured.Concat(frozen), PathComparer);
    }

    /// <summary>What the worker is told when a passing check is not taken as the step done yet.</summary>
    private static string UntouchedFilesMessage(IReadOnlyList<string> files) =>
        $"The check passed, but these files listed for this step were not changed: {string.Join(", ", files)}. " +
        $"{EditNow(files)} If a file needs no change, call the report_blocker tool with that file's name and the reason as its evidence; saying so in your reply does not count.";

    /// <summary>The one-sentence action for untouched listed files: edit now, without reading other files first.</summary>
    internal static string EditNow(IReadOnlyList<string> files) => files.Count == 1
        ? $"The step lists {files[0]}, which this step has not changed yet. Edit {files[0]} now with edit_file or write_file to do what the step text asks for it; you do not need to read other files first."
        : $"The step lists {string.Join(", ", files)}, which this step has not changed yet. Edit each of them now with edit_file or write_file to do what the step text asks for it; you do not need to read other files first.";

    /// <summary>What the worker is told when the one extra round did not change a listed file either.</summary>
    private static string StillUntouchedMessage(IReadOnlyList<string> files) =>
        $"The check passed, but these files listed for this step are still unchanged after one more round: {string.Join(", ", files)}. " +
        $"{EditNow(files)} If a file needs no change, call the report_blocker tool now with that file's name and the reason as its evidence; saying so in your reply does not count.";

    /// <summary>The run-log kind of a send-back for listed files still untouched after the extra round.</summary>
    private const string UntouchedSentBackKind = "untouched-files-again";

    /// <summary>The run-log kind of a step taken with listed files untouched once its send-backs ran out (HarnessOptions.UntouchedSendBacks).</summary>
    private const string UntouchedAcceptedKind = "untouched-files-accepted";

    /// <summary>
    /// How many times the step was sent back for still-untouched listed files since its last fresh start: a retry by hand, an automatic
    /// retry, or approving a blocked plan again.
    /// </summary>
    private int UntouchedSendBacksGiven(PlanRecord plan, PlanStep step) =>
        _store.StepEventsSinceRetry(plan.Id, step.Id).Count(runEvent => runEvent.Kind == UntouchedSentBackKind);

    /// <summary>
    /// The files that a report_blocker of the same round does not name. Its evidence is the file's name, as the tool asks, so a
    /// file the evidence names (by its path as listed or by its file name) is accepted as left alone on purpose.
    /// </summary>
    internal static IReadOnlyList<string> NotNamedByBlocker(IReadOnlyList<string> files, ModelBlocker? blocker)
    {
        string evidence = blocker?.Evidence.Replace('\\', '/') ?? string.Empty;
        return [.. files.Where(file => !UntouchedFileRules.NamedIn(evidence, file))];
    }
}
