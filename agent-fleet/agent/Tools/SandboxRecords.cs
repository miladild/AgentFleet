namespace AgentFleet;

/// <summary>The fleet's SSH key as the setup page shows it: where the key file is, whether it exists, its public half, and a problem if it cannot be used.</summary>
internal sealed record SshKeyInfo(string Path, bool Exists, string? PublicKey, string? Problem = null);

/// <summary>The result of one check of the sandbox machine, with a hint on how to fix it when the check fails.</summary>
internal sealed record SandboxProbe(bool Ok, string Detail, string? Hint);

/// <summary>One named step of the sandbox self-test, with its outcome and a hint when it failed.</summary>
internal sealed record SandboxTestStep(string Name, bool Ok, string Detail, string? Hint = null);

/// <summary>The full sandbox self-test: whether every step passed, each step's result, the machine's host key, and the container images still missing.</summary>
internal sealed record SandboxTestResult(bool Ok, IReadOnlyList<SandboxTestStep> Steps, string? HostKey, IReadOnlyList<string> MissingImages);

/// <summary>The state of the background job that downloads the container images, so the setup page can show progress.</summary>
internal sealed record SandboxPrepareStatus(string State, string Step, string? Output, string? Error, DateTimeOffset StartedAtUtc);

/// <summary>The result of installing the fleet's public key on the sandbox machine: whether it worked, a message for the user, and the machine's host key.</summary>
internal sealed record KeyInstallResult(bool Ok, string Message, string? HostKey);
