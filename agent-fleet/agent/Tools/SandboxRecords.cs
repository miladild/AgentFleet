namespace AgentFleet;

internal sealed record SshKeyInfo(string Path, bool Exists, string? PublicKey, string? Problem = null);

internal sealed record SandboxProbe(bool Ok, string Detail, string? Hint);

internal sealed record SandboxTestStep(string Name, bool Ok, string Detail, string? Hint = null);

internal sealed record SandboxTestResult(bool Ok, IReadOnlyList<SandboxTestStep> Steps, string? HostKey, IReadOnlyList<string> MissingImages);

internal sealed record SandboxPrepareStatus(string State, string Step, string? Output, string? Error, DateTimeOffset StartedAtUtc);

internal sealed record KeyInstallResult(bool Ok, string Message, string? HostKey);
