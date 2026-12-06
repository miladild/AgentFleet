namespace AgentFleet;

/// <summary>
/// The rung of a stuck step on small files: instead of a fresh conversation that works with tools, each round asks for the step's
/// files whole (see FileRewrite) and the runner writes them itself, only the ones the step lists. The check and everything after it
/// are as for any round.
/// </summary>
internal sealed partial class StepRunner
{
    private int RoundsAllowed(bool rewrite) => rewrite ? Harness.RewriteRounds : Options.RoundsPerRung;

    // Only the fresh rung, only a step with a check whose listed files are plain files, small enough for the answering machine's window.
    private bool Rewrites(PlanRecord plan, PlanStep step, int rung, string? node)
    {
        if (rung != RepairLadder.FreshRung || !Harness.EnableFileRewrite || step.Verify is null || Options.IsTestFirstTestsStep(step) ||
            string.IsNullOrWhiteSpace(plan.WorkingDirectory) || step.Files.Count is 0 or > RewriteFileRules.MaxRewriteFiles)
        {
            return false;
        }

        int budget = MachineProfile.RewriteFileBudget(Services.ContextWindowOf(node, step.Tier));
        if (budget == 0)
        {
            return false;
        }

        long characters = 0;
        foreach (string listed in step.Files)
        {
            if (listed.IndexOfAny(['*', '?']) >= 0 || RewriteFileRules.RewritePath(plan.WorkingDirectory, listed) is not { } full || Directory.Exists(full))
            {
                return false;
            }

            if (File.Exists(full))
            {
                characters += new FileInfo(full).Length;
            }
        }

        return characters <= budget;
    }

    private string RewriteMessage(PlanRecord plan, PlanStep step, string failure, IReadOnlyList<string> knownHints)
    {
        string root = plan.WorkingDirectory!;
        var files = new List<RewriteFile>();
        foreach (string listed in step.Files)
        {
            files.Add(new RewriteFile(FileRewrite.Normalize(listed), RewriteFileRules.ReadRewriteFile(RewriteFileRules.RewritePath(root, listed))));
        }

        // What the step does not list but needs to be seen: the failing test files (a test of an earlier step) and the project's
        // files the step's files import. Measured: a model rewrote a store it had never been shown while its own test was wrong.
        IEnumerable<string> failingTests = FailureLocation.ProjectFrames(failure, root).Select(frame => frame.Path)
            .Where(TestPaths.IsTestPath).Take(2);
        var readOnly = new List<RewriteFile>();
        long left = RewriteFileRules.MaxReadOnlyCharacters;
        foreach (string path in failingTests.Concat(RewriteFileRules.Imported(root, files)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (files.Any(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ||
                RewriteFileRules.ReadRewriteFile(RewriteFileRules.RewritePath(root, path)) is not { } text || text.Length > left)
            {
                continue;
            }

            left -= text.Length;
            readOnly.Add(new RewriteFile(path, text));
        }

        IReadOnlyList<PlanRunEvent> events = Store.StepEventsSinceRetry(plan.Id, step.Id);
        return FileRewrite.Prompt(step, new RewriteFileSet(files, readOnly), failure, RepairMessages.TriedLines(events),
            step.Files.Count > 1 ? RewriteFileRules.OnlyRewritten(events) : null, RewriteFileRules.UnchangedRounds(events) > 0, knownHints);
    }
}
