namespace AgentFleet;

internal enum FleetContextPatchStatus
{
    Updated,
    NotFound,
    Conflict,
    InvalidContextLength
}

internal sealed record FleetContextPatchResult(
    FleetContextPatchStatus Status,
    FleetConfig? Config,
    string Version,
    string? Reason);
