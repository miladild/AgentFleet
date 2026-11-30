namespace AgentFleet;

/// <summary>
/// The fixed rules of the leftover-file check (see PlanRunner's unlisted part): which created file is a shell artifact,
/// which paths belong to the fleet or to a dependency or version-control folder, and how many file names a message lists.
/// Nothing here reads runner state.
/// </summary>
internal static class UnlistedFileRules
{
    /// <summary>How many file names the extra round lists before it only counts the rest.</summary>
    internal const int UnlistedNamesShown = 10;

    /// <summary>
    /// A file a shell made out of a redirect aimed at a name that shell does not know: "> $null" typed into cmd or sh makes a file
    /// called $null. No step wants it.
    /// </summary>
    internal static bool IsShellRedirectArtifact(string relative) =>
        relative.Replace('\\', '/').Split('/')[^1].Equals("$null", StringComparison.Ordinal);

    /// <summary>A path inside the fleet's own folder or a dependency or version-control folder: the fleet or the tools wrote it, not the step.</summary>
    internal static bool IsFleetOrDependencyPath(string relative) =>
        relative.Replace('\\', '/').Split('/').Any(part => part is "node_modules" or ".git" or ".agent-fleet");
}
