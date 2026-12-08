namespace AgentFleet;

/// <summary>
/// Runs the step's check right after a test correction is written, and says whether the correction has to be put back. It
/// runs before any model round, so a correction that makes things worse is caught at once.
/// </summary>
internal sealed partial class TestRulingCoordinator
{
    /// <summary>
    /// Runs the step's check on the hub copy right after a correction was written, before any model round. Measured: one correction
    /// left the same assertion failing and the step lost 20 minutes before a second ruling; another removed an import a passing test
    /// still used. A correction is kept when the check passes, or when it fails on fewer of the same tests and on no new one. Returns
    /// why it must be put back otherwise; a check that cannot run keeps the correction, as before this check existed.
    /// </summary>
    private async Task<(bool PassesNow, string? UndoBecause)> CheckCorrectionAsync(PlanRecord plan, PlanStep step, IReadOnlyList<string> before,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(step.Verify))
        {
            return (false, null);
        }

        if (await RunCorrectionCheckAsync(plan, step.Id, step.Verify, cancellationToken) is not { } checkedRun)
        {
            return (false, null);
        }

        if (checkedRun.Passed)
        {
            return (true, null);
        }

        if (StepAcceptance.CommandMissing(checkedRun.Output))
        {
            return (false, null);
        }

        return (false, CorrectionUndoReason(checkedRun.Output, before));
    }

    // The check's result, or null when it could not run. A check that throws is logged here, so the correction is kept.
    private async Task<(bool Passed, string Output)?> RunCorrectionCheckAsync(PlanRecord plan, int stepId, string command,
        CancellationToken cancellationToken)
    {
        try
        {
            using (WorkerWorkspaceContext.Suspend())
            {
                return await _commands.RunRepairCommandAsync(plan, CorrectionCheckCommand(command), cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the check after a test correction could not run.", plan.Id, stepId);
            return null;
        }
    }

    /// <summary>The flags a correction check adds to a plain node test command, so a hanging test cannot hold the check until its time limit.</summary>
    internal const string CorrectionCheckFlags = "--test-force-exit --test-timeout=10000";

    /// <summary>
    /// The command the correction check runs: the step's own command, with the force-exit and per-test limit flags placed after
    /// "--test" when it is a plain node test command that sets neither limit. Any other command is returned as it is. The stored
    /// step text is never changed.
    /// </summary>
    internal static string CorrectionCheckCommand(string command)
    {
        if (command.Contains("--test-timeout", StringComparison.Ordinal))
        {
            return command;
        }

        string flags = command.Contains("--test-force-exit", StringComparison.Ordinal) ? "--test-timeout=10000" : CorrectionCheckFlags;
        return OpenHandlePreload.FirstNodeTestCommand(command) is { } place &&
            WorkerTestCommands.WithFlagsAfterTest(command[place.Start..place.End], flags) is { } bounded
            ? string.Concat(command.AsSpan(0, place.Start), bounded, command.AsSpan(place.End))
            : command;
    }

    /// <summary>True when the output is that of a command that was killed at its time limit, so what it printed is only a part.</summary>
    internal static bool WasKilled(string output) =>
        output.Contains("command exceeded the", StringComparison.Ordinal) && output.Contains("was killed", StringComparison.Ordinal);

    /// <summary>
    /// Why a correction has to be put back, or null to keep it. It is kept when the failing items after it are a smaller set of the
    /// ones before, with none added. A killed check reports only some items: an item it did not report is unknown, not still
    /// failing, so a before-item counts as fixed only when the partial output names it without failing it; a correction that adds a
    /// failing item or leaves the same set is put back.
    /// </summary>
    internal static string? CorrectionUndoReason(string output, IReadOnlyList<string> before)
    {
        IReadOnlyList<string> after = TestDispute.FailingItems(output);
        string[] added = [.. after.Where(item => !before.Contains(item, StringComparer.Ordinal))];
        if (added.Length > 0)
        {
            return $"with its correction the check fails on tests that did not fail before ({string.Join(", ", added.Take(StepAcceptance.FinalCheckNamesShown))})";
        }

        bool killed = WasKilled(output);
        bool removed = before.Any(item => !after.Contains(item, StringComparer.Ordinal) &&
            (!killed || output.Contains(item, StringComparison.OrdinalIgnoreCase)));
        return removed && (killed || after.Count > 0)
            ? null
            : $"with its correction the check still fails: {RunText.Cut(output, StepAcceptance.FinalCheckDetailCharacters)}";
    }
}
