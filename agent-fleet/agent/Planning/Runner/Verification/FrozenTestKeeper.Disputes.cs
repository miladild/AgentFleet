namespace AgentFleet;

/// <summary>
/// A frozen test the step's model disputed (dispute_test): the dispute is written to the run log, and a step that ends without a
/// passing check names the disputed test in its park text when every failure is one the frozen tests show.
/// </summary>
internal sealed partial class FrozenTestKeeper
{
    /// <summary>Writes the run-log line for a frozen test the step disputed: the tests it names and the reason it gives.</summary>
    internal void RecordDispute(StepEventScope at, TestDisputeCall dispute) =>
        _store.AddEvent(at.PlanId, at.Event(RunEventKind.TestDisputed, RunText.Cut($"Tests: {dispute.Tests}. Reason: {dispute.Reason}", 1000)));

    /// <summary>
    /// The names of up to five failing frozen tests, when a step ended without a passing check, its model disputed a frozen test
    /// since its last retry, and every failure is a frozen test; otherwise null.
    /// </summary>
    internal string? SuspectTestNames(PlanRecord plan, PlanStep step, string? lastCheckOutput)
    {
        if (!_store.StepEventsSinceRetry(plan.Id, step.Id).Any(runEvent => runEvent.Kind == RunEventKind.TestDisputed))
        {
            return null;
        }

        PlanRecord latest = _store.Get(plan.Id) ?? plan;
        var state = new TestDisputeState(TestFirstOn: true, OrdinaryStep: true, HasFrozenFiles: true, Disputed: true);
        if (!TestDispute.Evaluate(state, lastCheckOutput, ReadFrozenTestFiles(latest)).Suspect)
        {
            return null;
        }

        return string.Join(", ", TestDispute.FailingItems(lastCheckOutput).Take(5));
    }

    // The frozen test files as the hub copy holds them. A file that cannot be read is left out.
    private static IReadOnlyList<TestFileText> ReadFrozenTestFiles(PlanRecord plan)
    {
        var files = new List<TestFileText>();
        if (plan.FrozenTests is null || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return files;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.WorkingDirectory));
        foreach (PlanFrozenTestFile frozen in plan.FrozenTests.SelectMany(set => set.Files))
        {
            string full = Path.GetFullPath(Path.Combine(root, frozen.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                continue;
            }

            try
            {
                files.Add(new TestFileText(frozen.Path, File.ReadAllText(full)));
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                continue;
            }
        }

        return files;
    }
}
