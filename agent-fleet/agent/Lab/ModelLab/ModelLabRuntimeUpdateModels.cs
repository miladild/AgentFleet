namespace AgentFleet;

/// <summary>The stages of a training environment update, in order.</summary>
internal static class ModelLabRuntimeUpdateStages
{
    /// <summary>The new environment is being built beside the current one.</summary>
    public const string Installing = "installing";

    /// <summary>The new environment runs a small training job and exports a GGUF file.</summary>
    public const string Testing = "testing";

    /// <summary>The test passed; the links are being moved to the new environment.</summary>
    public const string Switching = "switching";

    /// <summary>The new environment is in use.</summary>
    public const string Done = "done";
}

/// <summary>
/// One environment update as the lab keeps it: the versions it installs, where it is, and how it ended. Status uses the
/// training job states (running, done, failed, stopped, interrupted).
/// </summary>
internal sealed record RuntimeUpdateJob
{
    /// <summary>The update id.</summary>
    public required string Id { get; init; }
    /// <summary>running, done, failed, stopped or interrupted.</summary>
    public required string Status { get; init; }
    /// <summary>The stage the update is in.</summary>
    public required string Stage { get; init; }
    /// <summary>The unsloth version the new environment installs. Its folder under envs is named after it.</summary>
    public required string UnslothVersion { get; init; }
    /// <summary>The unsloth_zoo version the new environment installs.</summary>
    public required string UnslothZooVersion { get; init; }
    /// <summary>The llama.cpp tag the environment uses. It is shared and stays at this tag.</summary>
    public required string LlamaCppTag { get; init; }
    /// <summary>When the update started.</summary>
    public required DateTimeOffset CreatedUtc { get; init; }
    /// <summary>When the update ended, or null while it runs.</summary>
    public DateTimeOffset? FinishedUtc { get; init; }
    /// <summary>The message of a failure, or null.</summary>
    public string? Error { get; init; }
    /// <summary>The last lines of the output of the step that failed, oldest first. Empty otherwise.</summary>
    public IReadOnlyList<string> FailureTail { get; init; } = [];
    /// <summary>The WSL distro the environment lives in.</summary>
    public required string Distro { get; init; }
    /// <summary>The WSL home folder that holds the lab folder.</summary>
    public required string Home { get; init; }
    /// <summary>The job folder inside WSL, where the test job's files and the setup pid are kept. Removed when the update ends.</summary>
    public required string JobDir { get; init; }
    /// <summary>True from the start of the test run until its runner has been seen to have ended. A restart that finds it ends the runner first.</summary>
    public bool RunnerMayRun { get; init; }
}

/// <summary>An update as the API answers it. It has no paths.</summary>
internal sealed record RuntimeUpdateView(
    string Id,
    string Status,
    string Stage,
    string UnslothVersion,
    string UnslothZooVersion,
    string LlamaCppTag,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? FinishedUtc,
    int ElapsedSeconds,
    string? Error,
    IReadOnlyList<string> FailureTail);

/// <summary>The versions a training environment reports. A version that is not known is null (an environment from before versions).</summary>
internal sealed record InstalledRuntime(string? UnslothVersion, string? UnslothZooVersion);

/// <summary>The installed versions, the newest ones on PyPI, and whether an update would change anything.</summary>
internal sealed record RuntimeCheckView(InstalledRuntime Installed, RuntimeReleases Available, bool UpdateAvailable);

/// <summary>The body of a request to update: the release numbers to install.</summary>
internal sealed record RuntimeUpdateRequest(string? UnslothVersion, string? UnslothZooVersion);
