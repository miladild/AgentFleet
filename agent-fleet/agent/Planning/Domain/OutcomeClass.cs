namespace AgentFleet;

/// <summary>
/// The kind of result a check or a test command gave, in the run log. The first two are about the work; the rest say the
/// environment or the runner got in the way, so the work is not blamed for them.
/// </summary>
internal enum OutcomeClass
{
    /// <summary>The command exited with zero.</summary>
    Pass,

    /// <summary>The command failed on its tests: a failing-test marker in the output and a non-zero exit.</summary>
    TestFailure,

    /// <summary>The code did not build or load: a build failure, or a name or module that is missing.</summary>
    CompileError,

    /// <summary>A non-zero exit that is none of the other classes.</summary>
    OtherError,

    /// <summary>The runner stopped the command at its time limit.</summary>
    TimeLimit,

    /// <summary>The process crashed: a forced exit that crashed, a native crash status, or an abort or segfault exit code.</summary>
    Crash,

    /// <summary>A cleanup after the command was refused, so the result says nothing about the work.</summary>
    CleanupRejected,

    /// <summary>The tests finished but left a connection or handle open.</summary>
    OpenHandle
}
