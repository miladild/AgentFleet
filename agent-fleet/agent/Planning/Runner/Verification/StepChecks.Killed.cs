namespace AgentFleet;

/// <summary>
/// node's test runner prints a failing test's error only when the whole run ends. A test that opens a server and fails before it
/// closes it keeps the process alive, so the check is killed at the timeout and the worker sees test names with no reason. When
/// a killed check printed failing tests, the same command is run once more with the runner told to exit when the tests are done,
/// so the errors print and the next round can fix them.
/// </summary>
internal sealed partial class StepChecks
{
    /// <summary>
    /// What the check's command prints when run again with the runner forced to exit, for a check that was killed after it printed
    /// failing tests. Null when the rerun does not apply or cannot run: it only adds evidence and never fails a step.
    /// </summary>
    private async Task<string?> RerunKilledTestRunAsync(PlanRecord plan, PlanStep step, IWorkerWorkspaceSession workspace,
        string? partialOutput, CancellationToken cancellationToken)
    {
        if (ForcedExitCrash.ForcedExitCommand(step.Verify) is not { } command || !PlanFailure.IsTestRunOutput(partialOutput) ||
            PlanFailure.FailureSignature(partialOutput).Items.Count == 0)
        {
            return null;
        }

        try
        {
            using IDisposable workerScope = workspace.Enter();
            (_, string output) = await _tools.RunRepairCommandAsync(plan, command, cancellationToken);
            return output;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the killed check could not be run again with the test runner forced to exit.", plan.Id, step.Id);
            return null;
        }
    }

    /// <summary>
    /// The failure of a check on a worker that threw: a command killed at its time limit on a worker that still answers (its
    /// files are synced all the same), or a worker that could not be reached.
    /// </summary>
    private async Task<(string Failure, bool TimedOut)> DescribeWorkerCheckExceptionAsync(PlanRecord plan, PlanStep step, int attempt,
        string tier, ModelAttemptResult model, IWorkerWorkspaceSession workspace, Exception exception, CancellationToken cancellationToken)
    {
        bool timedOutCheck = false;
        _logger.LogError(exception, "Worker verification or sync failed for plan {PlanId} step {StepId} on {Machine}.", plan.Id, step.Id, model.Machine);
        bool commandTimedOut = false;
        string? partialOutput = null;
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is WorkerCommandTimeoutException timedOut)
            {
                commandTimedOut = true;
                partialOutput = timedOut.PartialOutput;
                break;
            }
        }

        string failure;
        if (commandTimedOut && await workspace.AnswersAsync(cancellationToken))
        {
            timedOutCheck = true;
            string? rerun = await RerunKilledTestRunAsync(plan, step, workspace, partialOutput, cancellationToken);
            failure = TimedOutCheckFailure(workspace.CommandTimeout, partialOutput, plan.WorkingDirectory, rerun);
            // The killed run, and its rerun, may have written files into the worker project. The throw above skipped the
            // sync that follows a check in the try block, so the files are synced here, as after any other check.
            try
            {
                await _machines.SyncCheckedWorkspaceAsync(plan, step, attempt, tier, model.Machine, model.ModelNode, workspace, cancellationToken);
            }
            catch (Exception syncException) when (syncException is not OperationCanceledException)
            {
                _logger.LogError(syncException,
                    "Plan {PlanId} step {StepId}: the worker project could not be synced to the hub after a killed check on {Machine}.",
                    plan.Id, step.Id, model.Machine);
                failure = $"Worker workspace unavailable: verification or sync failed on {model.Machine}: {syncException.Message}";
            }
        }
        else
        {
            failure = $"Worker workspace unavailable: verification or sync failed on {model.Machine}: {exception.Message}";
        }

        return (failure, timedOutCheck);
    }

    private const string InfiniteLoopSentence = "A program or test that never ends is usually an infinite loop " +
        "(for example while (true) without a limit) or a wait that never completes. Make it finish.";

    private const string TestRunHint = "The test run did not end. A test that starts a server, a timer or a connection must close it in a finally block " +
        "(or an after hook): when an assertion fails before the close, the open handle keeps the process alive and hides the failure. " +
        "Close everything in finally, then fix the failing assertion shown above.";

    // The failure of a check whose command was killed at the timeout. What it printed before the kill is the evidence: a test run
    // prints its failing assertion before the process hangs, and the retry cannot see that unless the failure carries it.
    internal static string TimedOutCheckFailure(TimeSpan timeout, string? partialOutput, string? projectRoot, string? rerunOutput = null)
    {
        string failure = $"Error: command exceeded the {timeout.TotalSeconds:0}s timeout and was killed.\n\n";
        if (string.IsNullOrWhiteSpace(partialOutput)) return failure + "The check never finished. " + InfiniteLoopSentence;

        string printed = "\n\n--- output before it was killed ---\n" +
            PlanTools.ShortenCheckOutput(FailureLocation.ProjectRelative(partialOutput, projectRoot));
        if (PlanFailure.IsTestRunOutput(partialOutput))
        {
            string again = string.IsNullOrWhiteSpace(rerunOutput)
                ? string.Empty
                : "\n\n--- the same command run again with the test runner forced to exit, so the errors print ---\n" +
                  PlanTools.ShortenCheckOutput(FailureLocation.ProjectRelative(rerunOutput, projectRoot));
            return failure + "The check never finished." + printed + again + "\n\n" + TestRunHint;
        }

        return failure + "The check never finished. " + InfiniteLoopSentence + printed;
    }
}
