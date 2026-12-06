namespace AgentFleet;

/// <summary>
/// Recognises the crash node can raise while it exits on Windows, when a connection is still closing. A forced-exit run that hits it
/// says nothing about the tests.
/// </summary>
internal static class ForcedExitCrash
{
    /// <summary>
    /// Whether a test run's output shows the Windows crash at node's exit (libuv's UV_HANDLE_CLOSING assertion, raised while a
    /// connection is still closing). A forced-exit run that hits it says nothing about the tests, so the check is run as written.
    /// </summary>
    internal static bool ForcedExitCrashed(string? output) =>
        output is not null && (output.Contains("UV_HANDLE_CLOSING", StringComparison.Ordinal) ||
            output.Contains(@"src\win\async.c", StringComparison.Ordinal) || output.Contains("src/win/async.c", StringComparison.Ordinal));

    /// <summary>The flags added to a node test command for the rerun: exit when the tests are done, and stop a test that never ends.</summary>
    private const string ForcedExitFlags = "--test-force-exit --test-timeout=20000";

    /// <summary>
    /// The flag a step's own check is tried with first: exit when the tests are done. No per-test limit is added, so a test that
    /// legitimately takes long is not failed by it.
    /// </summary>
    internal const string FirstRunForcedExitFlags = "--test-force-exit";

    /// <summary>The per-test limit a check gets in the rounds after it hung: a test that never ends costs this long, not the whole time limit.</summary>
    private const string BoundedTimeoutFlag = "--test-timeout=10000";

    /// <summary>
    /// The command a check runs as in the rounds after it was killed at the time limit: the same plain node test command with the
    /// force-exit flag (when it has none) and a 10 second per-test limit placed after its test flag. Null when the command is not a
    /// plain node test command (npm scripts, piped or chained commands are not changed) or already sets a per-test limit. Only the
    /// executed form changes; the command stored in the plan does not.
    /// </summary>
    /// <param name="command">The step's check command as stored in the plan.</param>
    internal static string? BoundedCommand(string? command)
    {
        if (command is null || command.Contains("--test-timeout", StringComparison.Ordinal))
        {
            return null;
        }

        string flags = command.Contains("--test-force-exit", StringComparison.Ordinal)
            ? BoundedTimeoutFlag
            : "--test-force-exit " + BoundedTimeoutFlag;
        return WorkerTestCommands.WithFlagsAfterTest(command, flags);
    }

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

        return WorkerTestCommands.WithFlagsAfterTest(command, flags);
    }
}
