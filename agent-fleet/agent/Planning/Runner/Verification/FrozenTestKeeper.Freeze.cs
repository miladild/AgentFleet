using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Freezes, restores and heals the accepted test files of a plan: which set each implementation step is held to,
/// the freezing and putting back of the files, the hub copies, and the run event that records what was frozen or
/// restored. The tests step's decision is in FrozenTestKeeper.cs.
/// </summary>
internal sealed partial class FrozenTestKeeper
{
    /// <summary>
    /// The frozen sets whose implementation step is this step: the first ordinary step after the tests step that names
    /// a non-test code file. Several tests steps can name the same implementation step, and each of their sets must
    /// then be proven.
    /// </summary>
    internal IReadOnlyList<PlanFrozenTestSet> ImplementationSetsFor(PlanRecord plan, PlanStep step)
    {
        if (_options.TestFirst != TestFirstMode.On || plan.FrozenTests is not { Count: > 0 }) return [];
        return plan.FrozenTests.Where(set => ImplementationStepFor(plan.Steps, set)?.Id == step.Id).ToArray();
    }

    /// <summary>
    /// The step that must prove a frozen set. A step whose own check runs the frozen command is preferred; otherwise
    /// the first code step after the tests step is held to it.
    /// </summary>
    internal static PlanStep? ImplementationStepFor(IReadOnlyList<PlanStep> steps, PlanFrozenTestSet set)
    {
        List<PlanStep> candidates = steps.Where(candidate => candidate.Id > set.StepId && !PlanTestsSteps.IsTestsKind(candidate) &&
            candidate.Files.Any(path => !TestPaths.IsTestPath(path) && TestFirst.IsCodeFile(path))).ToList();
        string command = set.Command.Trim();
        return candidates.FirstOrDefault(candidate => string.Equals(candidate.Verify?.Trim(), command, StringComparison.Ordinal))
            ?? candidates.FirstOrDefault();
    }

    /// <summary>
    /// Freezes the test files a tests step was accepted with, so they are fixed from now on. Their hashes come from the
    /// hub copy, which the step's sync has just brought up to date.
    /// </summary>
    internal void FreezeAcceptedTests(PlanRecord plan, PlanStep step, IReadOnlyList<string> files, List<string> frozenNow)
    {
        var entries = new List<PlanFrozenTestFile>();
        foreach (string file in files)
        {
            string relative;
            try
            {
                relative = WorkerWorkspacePath.RelativeToProject(file, plan.WorkingDirectory!);
            }
            catch (WorkerPathRefusedException)
            {
                continue;
            }

            string local = Path.Combine(plan.WorkingDirectory!, relative.Replace('/', Path.DirectorySeparatorChar));
            // The accepted bytes are kept before the set is recorded, so a set never names content that is not stored.
            if (File.Exists(local)) entries.Add(new PlanFrozenTestFile(relative, _store.SaveFrozenContent(plan.Id, File.ReadAllBytes(local))));
        }

        if (entries.Count == 0 || string.IsNullOrWhiteSpace(step.Verify)) return;
        _store.AddFrozenTests(plan.Id, new PlanFrozenTestSet(step.Id, step.Verify, entries));
        frozenNow.AddRange(entries.Select(entry => entry.Path));
    }

    /// <summary>
    /// Puts the frozen test files back before a check and before the implementation step's frozen run, because a
    /// command the model ran can change or delete one and no file tool sees that. The files put back are added to
    /// restoredNow.
    /// </summary>
    internal async Task RestoreFrozenTestsAsync(PlanRecord plan, IWorkerWorkspaceSession workspace, List<string> restoredNow,
        CancellationToken cancellationToken)
    {
        if (_options.TestFirst != TestFirstMode.On || plan.FrozenTests is not { Count: > 0 }) return;
        restoredNow.AddRange(await workspace.RestoreFrozenTestsAsync(cancellationToken));
    }

    /// <summary>
    /// Puts back the frozen test files of a step that ran on the hub, which has no worker copy. A file that differs is
    /// rewritten from the stored accepted bytes, and a file with no verified copy fails the round.
    /// </summary>
    internal void RestoreHubFrozenTests(PlanRecord plan, List<string> restoredNow)
    {
        foreach ((PlanFrozenTestFile frozen, string full) in HubFrozenFiles(plan))
        {
            if (FrozenFileMatches(full, frozen.Sha256)) continue;
            byte[]? accepted = _store.ReadFrozenContent(plan.Id, frozen.Sha256);
            if (accepted is null)
            {
                throw new FrozenTestsUnrestorableException($"The fixed test file {frozen.Path} was changed and could not be put back: " +
                    "no verified accepted copy is kept for it. Change the code, not the test.");
            }

            // A link at the test's path would take the write to a file outside the project, so the round fails instead.
            if (LinkedPaths.HasLinkedPathComponent(Path.GetFullPath(plan.WorkingDirectory!), full))
                throw new FrozenTestsUnrestorableException($"The fixed test file {frozen.Path} was changed and could not be put back, " +
                    "because the project holds a link at its path. Change the code, not the test.");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, accepted);
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                // Something the file system will not replace (a folder, a locked or read-only file) stands where the test belongs.
                throw new FrozenTestsUnrestorableException($"The fixed test file {frozen.Path} was changed and could not be put back, " +
                    "because the project holds something else at its path. Change the code, not the test.");
            }

            restoredNow.Add(frozen.Path);
        }
    }

    /// <summary>
    /// Puts the accepted bytes back into the hub copy of each frozen file before a worker is staged, so the worker
    /// copies the accepted test. A file with no verified copy is left as it is: the worker restore still refuses a copy
    /// that does not match.
    /// </summary>
    internal void HealFrozenHubCopies(PlanRecord plan)
    {
        foreach ((PlanFrozenTestFile frozen, string full) in HubFrozenFiles(plan))
        {
            if (FrozenFileMatches(full, frozen.Sha256)) continue;
            byte[]? accepted = _store.ReadFrozenContent(plan.Id, frozen.Sha256);
            if (accepted is null || LinkedPaths.HasLinkedPathComponent(Path.GetFullPath(plan.WorkingDirectory!), full)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, accepted);
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                _logger.LogWarning(exception, "Could not put the accepted copy of frozen test {Path} back in the plan folder.", frozen.Path);
            }
        }
    }

    // The frozen files of the plan as it is in the store now, each with its full path in the project folder.
    private IEnumerable<(PlanFrozenTestFile Frozen, string Full)> HubFrozenFiles(PlanRecord plan)
    {
        PlanRecord current = _store.Get(plan.Id) ?? plan;
        if (_options.TestFirst != TestFirstMode.On || current.FrozenTests is not { Count: > 0 } || string.IsNullOrWhiteSpace(current.WorkingDirectory))
        {
            return [];
        }

        string root = Path.GetFullPath(current.WorkingDirectory);
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        // A stored path that leads out of the project folder is never read or written: a frozen file is inside the project by construction.
        return current.FrozenTests.SelectMany(set => set.Files)
            .Select(frozen => (frozen, Path.GetFullPath(Path.Combine(root, frozen.Path.Replace('/', Path.DirectorySeparatorChar)))))
            .Where(item => item.Item2.StartsWith(prefix, comparison))
            .ToArray();
    }

    private static bool FrozenFileMatches(string full, string sha256) =>
        File.Exists(full) && Sha256Hex.Upper(File.ReadAllBytes(full)) == sha256;

    /// <summary>
    /// Scopes the hub's file tools so they refuse to change the frozen files of a plan step that runs on the hub, as
    /// the worker's tools do.
    /// </summary>
    internal IDisposable? HubFrozenScopeFor(PlanRecord plan)
    {
        PlanRecord current = _store.Get(plan.Id) ?? plan;
        if (_options.TestFirst != TestFirstMode.On || current.FrozenTests is not { Count: > 0 } || string.IsNullOrWhiteSpace(current.WorkingDirectory))
        {
            return null;
        }

        return HubFrozenTestScope.Push(current.WorkingDirectory, WorkerWorkspaceManager.FrozenFilesOf(current));
    }

    /// <summary>
    /// Runs each distinct frozen command in the step's workspace and refuses the step when one fails or runs no tests.
    /// Returns the refusal, or null when the step may be accepted.
    /// </summary>
    internal async Task<string?> FrozenTestsRefusalAsync(PlanRecord plan, IReadOnlyList<PlanFrozenTestSet> sets, CancellationToken cancellationToken)
    {
        foreach (string command in sets.Select(set => set.Command).Distinct(StringComparer.Ordinal))
        {
            string output = await _tools.RunFrozenTestsAsync(plan, command, cancellationToken);
            bool noTests = CheckVacuity.NoTestsRan(output);
            if (!noTests && output.StartsWith("Exit code: 0", StringComparison.Ordinal)) continue;

            string tail = output.Length <= 4000 ? output : output[^4000..];
            return noTests
                ? $"Step not accepted: the fixed tests did not run. Make `{command}` run them; change the code, not the tests.\n\n{tail}"
                : $"Step not accepted: the fixed tests still fail. Make `{command}` pass; change the code, not the tests.\n\n{tail}";
        }

        return null;
    }

    /// <summary>
    /// The note sent to the model when frozen test files were put back: it says to change the code, not the tests, and
    /// names the files.
    /// </summary>
    internal static string RestoredNote(IEnumerable<string> files) =>
        $"These fixed test files were changed and have been put back; change the code, not the tests: {string.Join(", ", files.Distinct(StringComparer.Ordinal))}.";

    /// <summary>Writes one run event for each round that froze or restored something.</summary>
    internal void RecordFrozenTests(RepairRound round, IReadOnlyList<string> frozenNow, IReadOnlyList<string> restoredNow)
    {
        if (frozenNow.Count == 0 && restoredNow.Count == 0) return;
        ModelAttemptResult model = round.Site.Model;
        StepEventScope frozenAt = round.Scope;
        _store.AddEvent(frozenAt.PlanId, frozenAt.Event(RunEventKind.FrozenTests,
                JsonSerializer.Serialize(new { frozen = frozenNow.Count, restored = restoredNow.Count,
                    files = frozenNow.Concat(restoredNow).Distinct(StringComparer.Ordinal).ToArray() }))
            with { Node = model.ModelNode });
    }
}
