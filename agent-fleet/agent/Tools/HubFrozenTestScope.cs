namespace AgentFleet;

/// <summary>
/// The frozen test files of a plan step that runs on the hub. Ambient like the worker scope: it is set only while the model of such
/// an attempt runs, so the hub's own file tools refuse to change a frozen file, and no other request sees it.
/// </summary>
internal sealed class HubFrozenTestScope
{
    private static readonly AmbientScope<HubFrozenTestScope> CurrentScope = new();
    private readonly string _root;
    private readonly IReadOnlyList<PlanFrozenTestFile> _files;

    private HubFrozenTestScope(string root, IReadOnlyList<PlanFrozenTestFile> files)
    {
        _root = root;
        _files = files;
    }

    /// <summary>The frozen test scope of the running hub attempt, or null outside one.</summary>
    public static HubFrozenTestScope? Current => CurrentScope.Current;

    /// <summary>The full path of the project folder the frozen files belong to.</summary>
    public string Root => _root;

    /// <summary>Makes a frozen test scope for the project root and files current until the returned value is disposed.</summary>
    public static IDisposable Push(string projectRoot, IReadOnlyList<PlanFrozenTestFile> files) =>
        CurrentScope.Push(new HubFrozenTestScope(Path.GetFullPath(projectRoot), files));

    /// <summary>The refusal for the first given path that names a frozen file, or null when none does.</summary>
    public string? Refusal(params string[] paths) => Check(covering: false, paths);

    /// <summary>The refusal for a move or a delete: a path that holds a frozen file is refused as well as the file itself.</summary>
    public string? CoveringRefusal(params string[] paths) => Check(covering: true, paths);

    private string? Check(bool covering, string[] paths)
    {
        bool windowsNames = OperatingSystem.IsWindows();
        foreach (string path in paths)
        {
            // Resolved the way the tool resolves it, so the check looks at the file the tool would change. A name that GetFullPath
            // cannot resolve is compared as given, so it is not let through unchecked.
            string resolved;
            try
            {
                resolved = HubFileStorage.ResolveFull(path);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                resolved = HubFileStorage.ResolveAsGiven(path);
            }

            string? relative = FrozenTestFiles.ProjectRelativeOrNull(resolved, _root);
            if (relative is null) continue;
            if (windowsNames && FrozenTestFiles.HasShortName(relative)) return FrozenTestFiles.ShortNameRefusal;
            bool hit = covering ? FrozenTestFiles.Covers(_files, relative, windowsNames) : FrozenTestFiles.Contains(_files, relative, windowsNames);
            if (hit) return FrozenTestFiles.RefusalMessage;
        }

        return null;
    }
}
