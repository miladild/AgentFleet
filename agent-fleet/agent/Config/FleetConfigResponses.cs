
namespace AgentFleet;

/// <summary>Shared HTTP answers for config saves that are refused because the settings changed, or because a context length is invalid.</summary>
internal static class FleetConfigResponses
{
    /// <summary>The message the web UI shows when a save is refused because the settings file changed since it was loaded.</summary>
    public const string VersionConflictReason = "The settings changed since you opened them. Reload and try again.";

    /// <summary>Builds the 409 answer that tells the caller its copy of the settings is out of date.</summary>
    /// <param name="version">The current settings version, so the caller can reload.</param>
    public static IResult VersionConflict(string version) =>
        Results.Json(new { reason = VersionConflictReason, version }, statusCode: StatusCodes.Status409Conflict);

    /// <summary>Maps a failed context-length change to its HTTP answer.</summary>
    /// <param name="result">The result of the change.</param>
    /// <returns>The error answer, or null when the change was saved and the caller should send its own success answer.</returns>
    public static IResult? ContextPatchFailure(FleetContextPatchResult result) => result.Status switch
    {
        FleetContextPatchStatus.NotFound => Results.NotFound(),
        FleetContextPatchStatus.Conflict => VersionConflict(result.Version),
        FleetContextPatchStatus.InvalidContextLength => Results.BadRequest(new { reason = result.Reason }),
        _ => null
    };
}
