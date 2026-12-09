namespace AgentFleet;

/// <summary>
/// The project folder of a plan step that runs on the hub, used only to decide which files the hub's find, search and overview
/// tools may show: paths are judged from the project folder, as a worker judges them, so a walk started inside <c>.git</c> or
/// <c>node_modules</c> shows nothing of them. It changes nothing else: relative paths still resolve as before and nothing is
/// refused because of it.
/// </summary>
internal static class HubVisibilityScope
{
    private static readonly AmbientScope<string> Scope = new();

    /// <summary>The full path of the project folder in scope, or null when none is.</summary>
    public static string? Current => Scope.Current;

    /// <summary>The scope for a plan's working folder until the returned value is disposed, or null when the plan has none.</summary>
    /// <param name="workingDirectory">The plan's working folder, or null or blank when it has none.</param>
    public static IDisposable? For(string? workingDirectory) =>
        string.IsNullOrWhiteSpace(workingDirectory) ? null : Scope.Push(Path.GetFullPath(workingDirectory));
}
