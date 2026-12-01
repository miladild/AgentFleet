namespace AgentFleet;

internal sealed record SandboxExecutionResult(
    bool Succeeded,
    string Output,
    int? ExitCode,
    bool TimedOut,
    string? Error);
