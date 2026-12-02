namespace AgentFleet;

/// <summary>The outcome of a request to change one node's context length.</summary>
internal enum FleetContextPatchStatus
{
    /// <summary>The new context length was saved.</summary>
    Updated,

    /// <summary>No machine in the config has the requested name.</summary>
    NotFound,

    /// <summary>The caller's version of the settings is out of date, so nothing was saved.</summary>
    Conflict,

    /// <summary>The requested context length is outside the allowed range.</summary>
    InvalidContextLength
}

/// <summary>What a context-length change produced: its status, the saved config, the file version and any message.</summary>
/// <param name="Status">Whether the change was saved, and if not, why.</param>
/// <param name="Config">The saved config when the change was saved; null otherwise.</param>
/// <param name="Version">The version of the settings file after the attempt, for the caller's next save.</param>
/// <param name="Reason">The message to return to the caller when the change was not saved; null when it was.</param>
internal sealed record FleetContextPatchResult(
    FleetContextPatchStatus Status,
    FleetConfig? Config,
    string Version,
    string? Reason);
