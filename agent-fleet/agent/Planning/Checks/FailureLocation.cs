using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The source lines a failing check's output points at. A small model given a stack trace does not go and read the line it
/// names: it argues from the names of the failing tests (measured: it asserted that correct code did not throw, when the
/// line the output named was a test assertion that was wrong, and once blamed "the hub's stale node_modules" for an error
/// two lines below the frame that caused it). The runner reads the line and says it, so the cause is in front of the model.
/// Only files inside the project are read, and never through a link.
/// </summary>
internal static partial class FailureLocation
{
    private const int MaxFrames = 6;
    private const int MaxLineCharacters = 200;
    private const int MaxTextCharacters = 3000;
    private const int MaxTestLinesUp = 150;
    private const int ReservedCharacters = 200;
    private const long MaxFileBytes = 1_000_000;

    // The worker's workspace as the runner lays it out: <root>/plans/<plan id>/<machine>/project/.
    [GeneratedRegex(@"[^\s()'""<>]*?plans[\\/][0-9a-f]{32}[\\/][^\\/\s()'""<>]+[\\/]project[\\/]")]
    private static partial Regex WorkerProject();

    /// <summary>
    /// The output of a check with the project's own folder taken off its paths, so a stack frame reads "src/semver.js:35:28" and the model
    /// opens that path. With a worker's absolute path in it (a long path through the worker's plans folder) a small model read the long path
    /// (it is not a path its file tools take), or took it for another machine's copy and blamed that. On the replay of one real repair round
    /// the approved check passed after the round in 6 of 8 trials with the line and the paths cut, 4 of 8 with the line only, 2 of 8 without.
    /// </summary>
    public static string ProjectRelative(string text, string? projectRoot)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string result = WorkerProject().Replace(text, string.Empty);
        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            string root = projectRoot.TrimEnd('\\', '/');
            result = result.Replace(root.Replace('/', '\\') + "\\", string.Empty, StringComparison.OrdinalIgnoreCase);
            result = result.Replace(root.Replace('\\', '/') + "/", string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    /// <summary>
    /// "Where it failed" with each of the first stack frames that name a file of the project: the whole test a failing line sits in,
    /// as written, when the line is inside a test; otherwise the source line the frame names. Null when the output names none. The paths
    /// in the output may be those of another machine: the longest tail of each that is a file of the project is used.
    /// </summary>
    public static string? Describe(string? output, string? projectRoot, Func<string, bool>? writtenHere = null)
    {
        if (string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
        {
            return null;
        }

        var entries = EntriesFor(GroupByTest(LocateFrames(output, Path.GetFullPath(projectRoot))), writtenHere);
        return entries.Count == 0 ? null : ComposeWithinLimit(entries);
    }

    /// <summary>
    /// The project files a check's stack frames name, with the line, in the order the output gives them (each file and line once, at most
    /// MaxFrames * 3): the packet shows those test files whole and marks these lines. Paths are relative to the project, with "/".
    /// </summary>
    public static IReadOnlyList<(string Path, int Line)> ProjectFrames(string? output, string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
        {
            return [];
        }

        string root = Path.GetFullPath(projectRoot);
        var found = new List<(string Path, int Line)>();
        foreach ((string path, int line) in Frames(WithoutTestDeclarations(output)))
        {
            if (!IsDependency(path) && found.Count < MaxFrames * 3 && Read(root, path, line) is { } frame && !found.Contains((frame.Path, frame.Line)))
            {
                found.Add((frame.Path, frame.Line));
            }
        }

        return found;
    }

    /// <summary>
    /// "Where it failed" for a step: as Describe, but a failing test in a file the step lists was written by this step's worker, so it
    /// is not a rule the code has to meet and may be the part that is wrong.
    /// </summary>
    public static string? Describe(string? output, PlanRecord plan, PlanStep step)
    {
        string[] declared = FleetPlanContext.DeclaredPaths(plan, step).ToArray();
        string? root = plan.WorkingDirectory;
        return Describe(output, root, path =>
        {
            try
            {
                string full = Path.GetFullPath(Path.Combine(root!, path));
                return declared.Any(candidate => FleetPlanContext.Names(candidate, full));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                return false;
            }
        });
    }
}
