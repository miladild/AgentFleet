
namespace AgentFleet;

/// <summary>
/// The rung of a stuck step on small files: instead of a fresh conversation that works with tools, each round asks for the step's
/// files whole (see FileRewrite) and the runner writes them itself, only the ones the step lists. The check and everything after it
/// are as for any round.
/// </summary>
internal sealed partial class PlanRunner
{
    internal const string FileRewriteEvent = "file-rewrite";

    private int RoundsAllowed(bool rewrite) => rewrite ? _options.Harness.RewriteRounds : _options.RoundsPerRung;

    // Only the fresh rung, only a step with a check whose listed files are plain files, small enough for the answering machine's window.
    private bool Rewrites(PlanRecord plan, PlanStep step, int rung, string? node)
    {
        if (rung != RepairLadder.FreshRung || !_options.Harness.EnableFileRewrite || step.Verify is null || _options.IsTestsStep(step) ||
            string.IsNullOrWhiteSpace(plan.WorkingDirectory) || step.Files.Count is 0 or > RewriteFileRules.MaxRewriteFiles)
        {
            return false;
        }

        int budget = MachineProfile.RewriteFileBudget(ContextWindowOf(node, step.Tier));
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

    private string RewriteMessage(PlanRecord plan, PlanStep step, string failure)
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

        return FileRewrite.Prompt(step, files, readOnly, failure, RepairMessages.TriedLines(_store.StepEventsSinceRetry(plan.Id, step.Id)),
            step.Files.Count > 1 ? RewriteFileRules.OnlyRewritten(_store.StepEventsSinceRetry(plan.Id, step.Id)) : null);
    }

    // Writes the whole files of a reply where the step's work happens (the worker's copy, or the project on the hub). A file the step
    // does not list is not written; what was and was not written is logged.
    private async Task<StepAgentReply> WriteRewriteAsync(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine,
        string? modelMachine, int rung, int round, StepAgentReply reply, CancellationToken cancellationToken)
    {
        var written = new List<string>();
        var left = new List<string>();
        string[] listed = step.Files.Select(FileRewrite.Normalize).ToArray();
        foreach (RewriteFile file in FileRewrite.Parse(FileRewrite.Continued(reply.Text)))
        {
            string? path = listed.FirstOrDefault(candidate => candidate.Equals(file.Path, StringComparison.OrdinalIgnoreCase));
            if (path is null || RewriteFileRules.RewritePath(plan.WorkingDirectory!, path) is not { } full)
            {
                left.Add($"{file.Path} (not a file of this step)");
                continue;
            }

            string target = WorkerWorkspaceContext.Current is null ? full : path;
            string result = await WorkspaceTools.WriteFileAsync(target, file.Text!, cancellationToken);
            if (result.StartsWith("Wrote", StringComparison.Ordinal))
            {
                written.Add(path);
                StepEventScope writeAt = StepEventScope.For(plan, step, attempt, tier, modelMachine, machine, rung, round);
                _store.AddEvent(writeAt.PlanId, writeAt.Event(ChangingToolEvent, "write_file") with { Node = machine });
            }
            else
            {
                left.Add($"{path} ({RunText.Cut(result, 120)})");
            }
        }

        string summary = written.Count > 0 ? $"Rewrote {string.Join(", ", written)}." : "The reply held no whole file of this step to write.";
        if (left.Count > 0)
        {
            summary += $" Not written: {string.Join(", ", left)}.";
        }

        StepEventScope rewriteAt = StepEventScope.For(plan, step, attempt, tier, modelMachine, machine, rung, round);
        _store.AddEvent(rewriteAt.PlanId, rewriteAt.Event(FileRewriteEvent, summary) with { Node = machine });
        return reply with { Text = summary, ToolCalls = written.Count, EditToolCalled = written.Count > 0 };
    }
}
