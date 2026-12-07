namespace AgentFleet;

/// <summary>
/// Writes the whole files a rewrite round's reply carries, and logs which were written and which were left out. A rewrite round
/// asks the model for the step's files whole instead of for edits.
/// </summary>
internal sealed class RewriteWriter
{
    private readonly FleetPlanStore _store;

    /// <summary>Makes a writer that logs to the plan's run log in <paramref name="store"/>.</summary>
    public RewriteWriter(FleetPlanStore store)
    {
        _store = store;
    }

    /// <summary>
    /// Writes the whole files of a reply where the step's work happens (the worker's copy, or the project on the hub). A file the step
    /// does not list is not written; what was and was not written is logged under <paramref name="at"/>, on <paramref name="node"/>.
    /// </summary>
    public async Task<StepAgentReply> WriteAsync(StepAgentReply reply, PlanRecord plan, PlanStep step, StepEventScope at, string? node,
        CancellationToken cancellationToken)
    {
        var written = new List<string>();
        var left = new List<string>();
        string[] listed = [.. step.Files.Select(FileRewrite.Normalize)];
        foreach (RewriteFile file in FileRewrite.Parse(FileRewrite.Continued(reply.Text)))
        {
            string? path = listed.FirstOrDefault(candidate => candidate.Equals(file.Path, StringComparison.OrdinalIgnoreCase));
            if (path is null || RewriteFileRules.RewritePath(plan.WorkingDirectory!, path) is not { } full)
            {
                left.Add($"{file.Path} {RewriteFileRules.NotAStepFileText}");
                continue;
            }

            string target = WorkerWorkspaceContext.Current is null ? full : path;
            string held = await WorkspaceTools.ReadFileAsync(target, null, null, cancellationToken);
            if (!held.StartsWith("Error:", StringComparison.Ordinal) && RewriteFileRules.SameText(held, file.Text))
            {
                left.Add($"{path} {RewriteFileRules.UnchangedMarker} {path} already has exactly this content; nothing was written.)");
                continue;
            }

            string result = await WorkspaceTools.WriteFileAsync(target, file.Text!, cancellationToken);
            if (result.StartsWith("Wrote", StringComparison.Ordinal))
            {
                written.Add(path);
                _store.AddEvent(at.PlanId, at.Event(ToolCallLogKinds.ChangingToolEvent, "write_file") with { Node = node });
            }
            else
            {
                left.Add($"{path} ({RunText.Cut(result, 120)})");
            }
        }

        string summary = written.Count > 0 ? $"Rewrote {string.Join(", ", written)}." : RewriteFileRules.NothingWrittenText;
        if (left.Count > 0)
        {
            summary += $" Not written: {string.Join(", ", left)}.";
        }

        _store.AddEvent(at.PlanId, at.Event(ModelAttemptRunner.FileRewriteEvent, summary) with { Node = node });
        return reply with { Text = summary, ToolCalls = written.Count, EditToolCalled = written.Count > 0 };
    }
}
