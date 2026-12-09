namespace AgentFleet;

/// <summary>
/// Watches the model's tool calls of one attempt: each one is progress for the stall watch, a changing one is logged, and the stuck
/// guard sees test commands.
/// </summary>
internal sealed class ToolWatch
{
    // The tools that only read. Any other tool call, however small, counts as one that may have changed something.
    private static readonly HashSet<string> ReadOnlyTools = new(StringComparer.Ordinal)
    {
        "read_file", "list_directory", "find_files", "search_files", "project_overview", "get_plan", "search_context"
    };

    private readonly IPlanRunLog _store;
    private readonly PlanRunnerOptions _options;
    private readonly StuckStepLog _stuckLog;

    /// <summary>Makes the watcher of an attempt from the collaborators the attempts share.</summary>
    public ToolWatch(IPlanRunLog store, PlanRunnerOptions options, StuckStepLog stuckLog)
    {
        _store = store;
        _options = options;
        _stuckLog = stuckLog;
    }

    /// <summary>
    /// Makes the tool activity and the stall watch of an attempt and connects them. <paramref name="at"/> is the run-log scope of the
    /// round on <paramref name="machine"/>; <paramref name="workerStaged"/> is read at each call, because the worker is staged after the watch starts.
    /// <paramref name="testsStep"/> is true for the tests step of test-first mode: its tests are meant to fail while it edits them,
    /// so the edit-loop watch is left off.
    /// </summary>
    public (StepToolActivity Activity, ModelStallWatch Stall) Start(RoundContext conversation, StepEventScope at, string? machine, Func<bool> workerStaged,
        bool testsStep = false)
    {
        int editLoopAfterRuns = _options.Harness.EditLoopAfterRuns;
        // A round that goes on from a failed check, or a fresh conversation with a brief, is a repair round (see StepToolActivity.RepairRound).
        var activity = new StepToolActivity
        {
            RepairRound = conversation.RepairMessage is not null || !string.IsNullOrEmpty(conversation.Brief),
            EditLoop = editLoopAfterRuns > 0 && !testsStep ? new EditLoopWatch(editLoopAfterRuns) : null
        };
        var stall = new ModelStallWatch(_options.StallLimit, _options.StallGrace);
        activity.Observed = (toolName, command) =>
        {
            stall.Progress();
            // Only a worker round is reconciled after a restart, so only a worker round's changing calls go to the run log.
            if (workerStaged() && !ReadOnlyTools.Contains(toolName))
            {
                _store.AddEvent(at.PlanId, at.Event(ToolCallLogKinds.ChangingToolEvent, command is null ? toolName : $"{toolName}: {command}") with { Node = machine });
            }
        };
        if (_options.Harness.StuckGuardEnabled)
        {
            activity.StuckGuard = (family, outcome, output) => _stuckLog.Observe(at, family, outcome, output, "a test command the model ran");
        }

        return (activity, stall);
    }
}
