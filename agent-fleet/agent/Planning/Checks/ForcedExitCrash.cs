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
