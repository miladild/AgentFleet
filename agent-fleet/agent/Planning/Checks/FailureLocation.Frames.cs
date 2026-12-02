using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds the file and line that a check's output names, in the formats the common runners and compilers print, and says
/// whether any of them is a file of the project rather than a dependency.
/// </summary>
internal static partial class FailureLocation
{
    // file.ext:line or file.ext:line:column, as Node, Jest, Vitest, pytest and many compilers print it.
    [GeneratedRegex(@"(?<path>(?:[A-Za-z]:)?[^\s():""'<>|*?]+\.[A-Za-z0-9]{1,5}):(?<line>\d+)(?::\d+)?")]
    private static partial Regex Colon();

    [GeneratedRegex(@"File ""(?<path>[^""]+)"", line (?<line>\d+)")]
    private static partial Regex Python();

    // in path:line 12 (.NET).
    [GeneratedRegex(@" in (?<path>[^\r\n]+?):line (?<line>\d+)")]
    private static partial Regex Dotnet();

    private static readonly string[] NotTheProject = ["node_modules", "site-packages", "dist-packages", ".nuget", "/usr/lib/", "\\dotnet\\shared\\"];

    // node:test prints "test at <file>:<line>:<column>" before each failure. That names where the test was declared (its position is
    // often not mapped back to the source), not where it failed, so it is not a frame.
    private static string WithoutTestDeclarations(string output) =>
        string.Join('\n', output.Split('\n').Where(line => !line.TrimStart().StartsWith("test at ", StringComparison.Ordinal)));

    // A frame into a dependency, the runtime or a link is not code of the project.
    private static bool IsDependency(string path) =>
        NotTheProject.Any(part => path.Contains(part, StringComparison.OrdinalIgnoreCase)) || path.StartsWith("node:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when a line of check output is a stack frame (or any other text) that names a file of the project, not a dependency.
    /// </summary>
    internal static bool NamesProjectFile(string line) => Frames(line).Any(frame => !IsDependency(frame.Path));

    // The frames in the order the output gives them.
    private static IEnumerable<(string Path, int Line)> Frames(string output) =>
        new[] { Colon(), Python(), Dotnet() }
            .SelectMany(pattern => pattern.Matches(output).Cast<Match>())
            .OrderBy(match => match.Index)
            .Select(match => (match.Groups["path"].Value, int.TryParse(match.Groups["line"].Value, out int line) ? line : 0));
}
