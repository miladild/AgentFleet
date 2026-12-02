namespace AgentFleet;

/// <summary>The outcome of one command run in the sandbox: whether it succeeded, what it printed, its exit code, and whether the time limit stopped it.</summary>
internal sealed record SandboxExecutionResult(
    bool Succeeded,
    string Output,
    int? ExitCode,
    bool TimedOut,
    string? Error);
