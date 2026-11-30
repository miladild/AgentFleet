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
}
