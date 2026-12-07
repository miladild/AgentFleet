namespace AgentFleet;

/// <summary>
/// A passing check does not accept a step that left files the plan does not name in the project folder, such as scratch scripts
/// and test data written next to the code. The worker gets one extra round in the same conversation to delete what it only used
/// for trying things. The step is accepted after that round even if files remain; the step-done note still names them.
/// </summary>
internal sealed partial class StepAcceptance
{
    /// <summary>The run-log kind of the one extra round a passing step is given for the files it created that the plan does not name.</summary>
    private const string UnlistedRoundKind = "unlisted-files";

    /// <summary>The files a step's check runs removed, by plan and step, for the step-done note (see RemoveCheckLeftoversAsync).</summary>
    private readonly RemovedLeftovers _leftoversRemoved = new();

    /// <summary>
    /// The files this step created that the plan does not name and that a passing check would otherwise accept as they are. These
    /// are the files the step-done note reports (see StrayFiles), less the ones that are not leftovers: incidental files that a
    /// package manager or a build rewrites, and anything in the fleet's own folder or a dependency or version-control folder. A file
    /// that a failing check of this step named is still asked about: that note was a report, not a deletion. Paths are relative, with
    /// forward slashes. Empty when the rule does not apply: the tests step of test-first mode, the final check of a longer plan, and
    /// a plan without a project folder.
    /// </summary>
    private IReadOnlyList<string> UnlistedNewFiles(PlanRecord plan, PlanStep step, bool isFinalValidation)
    {
        if (_options.IsTestFirstTestsStep(step) || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return [];
        }

        // The final check of a longer plan only validates, and running it may leave files of its own, so it is asked about nothing
        // except a file no check or tool writes on purpose.
        bool onlyShellArtifacts = isFinalValidation && plan.Steps.Count > 1;
        return [.. _baselines.StrayFiles(plan, step, int.MaxValue)
            .Where(file => !IncidentalFiles.IsIncidentalFile(file) && !UnlistedFileRules.IsFleetOrDependencyPath(file) && (!onlyShellArtifacts || UnlistedFileRules.IsShellRedirectArtifact(file)))
            .Select(file => file.Replace('\\', '/'))];
    }

    /// <summary>The file names for a message or a run-log detail: the first few, then how many more there are.</summary>
    private static string UnlistedNames(IReadOnlyList<string> files)
    {
        string shown = string.Join(", ", files.Take(UnlistedFileRules.UnlistedNamesShown));
        int more = files.Count - UnlistedFileRules.UnlistedNamesShown;
        return more > 0 ? $"{shown}, and {more} more" : shown;
    }

    /// <summary>What the worker is told when a passing check is not taken as the step done yet, because of the files it left behind.</summary>
    private static string UnlistedFilesMessage(IReadOnlyList<string> files) =>
        $"The check passed, but these files were created and are not part of this step: {UnlistedNames(files)}. " +
        "Delete the ones you only used for trying things (delete_file). If a test writes files into the project, change the test to write under " +
        "the OS temp folder with a unique name and remove them, then delete the leftovers. Keep a file only if the step needs it.";

    /// <summary>
    /// The part of a round's start snapshot that putting back discarded work may restore: the files the step found in the project when
    /// it started. Restoring is for earlier work. A file this step created in an earlier round is not that, so a worker that deletes it
    /// as a leftover (the extra round asks for this) is not overruled. Without a start record the snapshot is used as it is.
    /// </summary>
    internal PlanTools.WorkSnapshot? EarlierWorkOnly(PlanRecord plan, PlanStep step, PlanTools.WorkSnapshot? work)
    {
        if (work is null || _baselines.FilesAtStart(plan, step) is not { } atStart)
        {
            return work;
        }

        return work with { Files = work.Files.Where(file => atStart.Contains(file.Key)).ToDictionary(file => file.Key, file => file.Value) };
    }

    /// <summary>
    /// Removes the files a step's check run created in the project folder, right after the check (see TestRunLeftovers), so the
    /// passing check is not sent back for them. It runs where the check ran: the worker's copy when the step had a worker.
    /// </summary>
    internal async Task RemoveCheckLeftoversAsync(LadderRound round, IReadOnlyList<string>? before, CancellationToken cancellationToken)
    {
        PlanRecord plan = round.Site.Plan;
        PlanStep step = round.Site.Step;
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return;
        }

        StepEventScope at = round.Scope;
        LeftoverRemoval removal = await _tools.RemoveTestRunLeftoversAsync(plan.WorkingDirectory, before, _baselines.FilesToCreate(plan, step) ?? [], cancellationToken);
        if (removal.Removed.Count == 0)
        {
            // A folder that is not a git repository has no listing by nature, and saying so on every run would be noise.
            if (removal.Skipped is { } reason && (before is not null || Directory.Exists(Path.Combine(plan.WorkingDirectory, ".git"))))
            {
                // Said in the run log, so files left in the project can be explained afterwards.
                _events.Record(at, RunEventKind.LeftoversSkipped, $"The runner did not remove any files a test run created: {reason}");
            }

            return;
        }

        _leftoversRemoved.Add(plan.Id, step.Id, removal.Removed);
        _events.Record(at, RunEventKind.LeftoversRemoved,
            $"A test run created files the plan does not name, and the runner removed them: {UnlistedNames(removal.Removed)}.", removal.Removed);
    }

    /// <summary>
    /// Removes, from a step that passed, the new files the plan does not name that are certainly scratch (see TestRunLeftovers.ScratchFiles),
    /// and the folders that leaves empty. Files that existed when the step started are never touched. What remains unlisted is reported
    /// by the unlisted-files rule as before. A step that ran on a worker has the files removed in the worker's copy too (in one batch),
    /// so they do not come back with the next sync; the hub's copy is cleared as always.
    /// </summary>
    private async Task RemoveScratchFilesAsync(AcceptedRound round, CancellationToken cancellationToken)
    {
        PlanRecord plan = round.Plan;
        PlanStep step = round.Step;
        if (_options.IsTestFirstTestsStep(step) || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return;
        }

        IReadOnlyList<string> scratch = TestRunLeftovers.ScratchFiles(plan.WorkingDirectory, _baselines.StrayFiles(plan, step, int.MaxValue));
        if (scratch.Count == 0)
        {
            return;
        }

        IReadOnlyList<string> removedOnWorker = [];
        if (round.Model.Workspace is { } worker)
        {
            try
            {
                using (worker.Enter())
                {
                    removedOnWorker = await TestRunLeftovers.RemoveAsync(plan.WorkingDirectory, scratch, [], WorkspaceTools.DeleteLeftoverBatchAsync, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The worker may have dropped; the step is already accepted, and the hub copy is cleared below.
                _logger.LogWarning(exception, "Scratch files could not be removed on worker {Machine}.", worker.Machine);
            }
        }

        IReadOnlyList<string> removedOnHub = TestRunLeftovers.Remove(plan.WorkingDirectory, scratch, []);
        string[] removed = [.. removedOnHub.Concat(removedOnWorker).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (removed.Length == 0)
        {
            return;
        }

        _leftoversRemoved.Add(plan.Id, step.Id, removed);
        _events.Record(round.At, RunEventKind.LeftoversRemoved,
            $"A test run created files the plan does not name, and the runner removed them: {UnlistedNames(removed)}.", removed);
    }

    /// <summary>The sentence the step-done note carries for the files the step's check runs removed, or nothing when none were.</summary>
    internal string LeftoversDetail(PlanRecord plan, PlanStep step) =>
        _leftoversRemoved.Of(plan.Id, step.Id) is { Count: > 0 } removed
            ? $"Test runs created files the plan does not name, and the runner removed them: {UnlistedNames(removed)}."
            : string.Empty;
}
