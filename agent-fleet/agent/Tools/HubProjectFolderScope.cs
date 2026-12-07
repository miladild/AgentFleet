namespace AgentFleet;

/// <summary>
/// The project folder that relative paths of the hub file tools resolve against while a plan session that only reads (a ruler, a
/// reviewer, a check auditor) runs on the hub. The prompt names files relative to the project, so the tools must resolve them
/// there, not in the backend's own folder, or a ruler in a live run would read the fleet's own files instead of the plan's.
/// </summary>
internal static class HubProjectFolderScope
{
    private static readonly AmbientScope<string> Scope = new();

    /// <summary>The full path of the project folder in scope, or null when none is.</summary>
    public static string? Current => Scope.Current;

    /// <summary>Makes the folder (resolved to a full path) the project folder until the returned value is disposed.</summary>
    public static IDisposable Push(string projectFolder) => Scope.Push(Path.GetFullPath(projectFolder));

    /// <summary>The scope for a plan's working folder, or null when the plan has none.</summary>
    /// <param name="workingDirectory">The plan's working folder, or null or blank when it has none.</param>
    public static IDisposable? For(string? workingDirectory) =>
        string.IsNullOrWhiteSpace(workingDirectory) ? null : Push(workingDirectory);
}
