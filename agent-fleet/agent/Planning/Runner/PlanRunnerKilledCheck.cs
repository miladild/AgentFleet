using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// node's test runner prints a failing test's error only when the whole run ends. A test that opens a server and fails before it
/// closes it keeps the process alive, so the check is killed at the timeout and the worker sees test names with no reason. When
/// a killed check printed failing tests, the same command is run once more with the runner told to exit when the tests are done,
/// so the errors print and the next round can fix them.
/// </summary>
internal sealed partial class PlanRunner
{
    /// <summary>The flags added to a node test command for the rerun: exit when the tests are done, and stop a test that never ends.</summary>
    private const string ForcedExitFlags = "--test-force-exit --test-timeout=20000";

    /// <summary>
    /// The flag a step's own check is tried with first: exit when the tests are done. No per-test limit is added, so a test that
    /// legitimately takes long is not failed by it.
    /// </summary>
    internal const string FirstRunForcedExitFlags = "--test-force-exit";

    /// <summary>The per-test limit a worker's own node test command gets: a test that runs longer than this fails by itself.</summary>
    internal const string WorkerTestTimeoutFlag = "--test-timeout=30000";

    /// <summary>
    /// The flags added to a worker's own plain node test command when it has neither: exit when the tests are done, and fail one test
    /// that runs past the per-test limit, so one hanging test does not hold the whole command until its own limit.
    /// </summary>
    internal const string WorkerTestFlags = "--test-force-exit " + WorkerTestTimeoutFlag;

    // The first "--test" flag of a node command (node, tsx, or either through npx), as a whole word (not --test-name-pattern and the like).
    [GeneratedRegex(@"^(?<head>\s*(?:npx\s+(?:(?:-y|--yes)\s+)?)?(?:node|tsx)\s(?:[^&|;]*?\s)?)--test(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex NodeTestFlag();

    // The characters that chain or pipe commands in a shell, besides "&&".
    private static readonly char[] ChainCharacters = ['|', ';'];

    /// <summary>
    /// The command a worker's plain node test call runs: the same command with the per-test limit added after "--test", and the
    /// force-exit flag too when the worker did not add it. A piped or chained command gets the flags in its first node test command
    /// (wherever it stands in the line, so after "cd app &amp;&amp;" too); the rest of the text is kept as the worker wrote it. Null when
    /// the command already sets a per-test limit, or when none of its commands is a node test command. A step's own check is not
    /// changed by this (see FirstRunForcedExitFlags).
    /// </summary>
    internal static string? WorkerTestCommand(string? command)
    {
        if (command is null || command.Contains("--test-timeout", StringComparison.Ordinal))
        {
            return null;
        }

        string flags = command.Contains("--test-force-exit", StringComparison.Ordinal) ? WorkerTestTimeoutFlag : WorkerTestFlags;
        if (OpenHandlePreload.FirstNodeTestCommand(command) is not { } place)
        {
            return null;
        }

        // The test run gets the flags; everything before it and after it is kept as the worker wrote it.
        return WithFlagsAfterTest(command[place.Start..place.End], flags) is { } changed
            ? string.Concat(command.AsSpan(0, place.Start), changed, command.AsSpan(place.End))
            : null;
    }

    /// <summary>
    /// Whether a test run's output shows the Windows crash at node's exit (libuv's UV_HANDLE_CLOSING assertion, raised while a
    /// connection is still closing). A forced-exit run that hits it says nothing about the tests, so the check is run as written.
    /// </summary>
    internal static bool ForcedExitCrashed(string? output) =>
        output is not null && (output.Contains("UV_HANDLE_CLOSING", StringComparison.Ordinal) ||
            output.Contains(@"src\win\async.c", StringComparison.Ordinal) || output.Contains("src/win/async.c", StringComparison.Ordinal));

    /// <summary>
    /// The command with the runner's force-exit flags added, or null when it is not a plain node test command or already carries
    /// them. A command that pipes or chains others is left alone: a rerun of part of it would not be the check.
    /// </summary>
    internal static string? ForcedExitCommand(string? command, string flags = ForcedExitFlags)
    {
        if (command?.Contains("--test-force-exit", StringComparison.Ordinal) == true)
        {
            return null;
        }

        return WithFlagsAfterTest(command, flags);
    }

    // The position of the first "&&", "|" or ";" in a command, or -1 when it has none. A single "&" (a redirect such as 2>&1) is not one.
    private static int FirstChainOperator(string command)
    {
        int and = command.IndexOf("&&", StringComparison.Ordinal);
        int other = command.IndexOfAny(ChainCharacters);
        return and < 0 ? other : other < 0 ? and : Math.Min(and, other);
    }

    // The command with the flags put right after its first "--test" flag, or null when the command is empty, chains or pipes
    // commands, or is not a node test command.
    private static string? WithFlagsAfterTest(string? command, string flags)
    {
        if (string.IsNullOrWhiteSpace(command) || FirstChainOperator(command) >= 0)
        {
            return null;
        }

        Match flag = NodeTestFlag().Match(command);
        return flag.Success ? string.Concat(flag.Groups["head"].Value, "--test ", flags, command.AsSpan(flag.Length)) : null;
    }

    /// <summary>
    /// What the check's command prints when run again with the runner forced to exit, for a check that was killed after it printed
    /// failing tests. Null when the rerun does not apply or cannot run: it only adds evidence and never fails a step.
    /// </summary>
    private async Task<string?> RerunKilledTestRunAsync(PlanRecord plan, PlanStep step, IWorkerWorkspaceSession workspace,
        string? partialOutput, CancellationToken cancellationToken)
    {
        if (ForcedExitCommand(step.Verify) is not { } command || !PlanFailure.IsTestRunOutput(partialOutput) ||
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
                await SyncCheckedWorkspaceAsync(plan, step, attempt, tier, model, workspace, cancellationToken);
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
}
