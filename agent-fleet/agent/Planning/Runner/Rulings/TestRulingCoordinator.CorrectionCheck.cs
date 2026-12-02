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
                return await _tools.RunRepairCommandAsync(plan, command, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the check after a test correction could not run.", plan.Id, stepId);
            return null;
        }
    }

    // Null keeps the correction: the check fails on no test that did not fail before, and on fewer of the tests that did.
    private static string? CorrectionUndoReason(string output, IReadOnlyList<string> before)
    {
        IReadOnlyList<string> after = TestDispute.FailingItems(output);
        string[] added = after.Where(item => !before.Contains(item, StringComparer.Ordinal)).ToArray();
        if (added.Length > 0)
        {
            return $"with its correction the check fails on tests that did not fail before ({string.Join(", ", added.Take(StepAcceptance.FinalCheckNamesShown))})";
        }

        return after.Count > 0 && after.Count < before.Count
            ? null
            : $"with its correction the check still fails: {RunText.Cut(output, StepAcceptance.FinalCheckDetailCharacters)}";
    }
}
