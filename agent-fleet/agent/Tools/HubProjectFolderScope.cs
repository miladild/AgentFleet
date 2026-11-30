namespace AgentFleet;

/// <summary>
/// The project folder that relative paths of the hub file tools resolve against while a plan session that only reads (a ruler, a
/// reviewer, a check auditor) runs on the hub. Its prompt names files relative to the project; without this they resolved against
/// the backend's own folder, and a ruler in a live run read the fleet's own files instead of the plan's.
/// </summary>
internal static class HubProjectFolderScope
{
    private static readonly AsyncLocal<string?> CurrentFolder = new();

    public static string? Current => CurrentFolder.Value;

    public static IDisposable Push(string projectFolder)
    {
        string? previous = CurrentFolder.Value;
        CurrentFolder.Value = Path.GetFullPath(projectFolder);
        return new Restore(previous);
    }

    /// <summary>The scope for a plan's folder, or null when the plan has none.</summary>
    public static IDisposable? For(PlanRecord plan) =>
        string.IsNullOrWhiteSpace(plan.WorkingDirectory) ? null : Push(plan.WorkingDirectory);

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => CurrentFolder.Value = previous;
    }
}
