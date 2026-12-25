using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds the files that a plan's fixed tests load. The tests are written first and may name a file that no step lists; the step that
/// makes them pass has to create it, so it is part of the work and not a leftover.
/// </summary>
internal static partial class FilesTestsLoad
{
    /// <summary>
    /// The full paths, without extension, that the tests name in quotes, read from the test's own folder and from the project folder.
    /// The extension is left out because a TypeScript test may load "./points.js" where the file is points.ts.
    /// </summary>
    /// <param name="root">The project folder.</param>
    /// <param name="tests">The fixed test files, relative to the project folder.</param>
    internal static HashSet<string> Of(string root, IEnumerable<string> tests)
    {
        var loaded = new HashSet<string>(PathComparison.Comparer);
        foreach (string test in tests.Select(test => Path.GetFullPath(Path.Combine(root, test))))
        {
            foreach (string named in PathsIn(ReadText(test)))
            {
                loaded.Add(WithoutExtension(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test) ?? root, named))));
                loaded.Add(WithoutExtension(Path.GetFullPath(Path.Combine(root, named))));
            }
        }

        return loaded;
    }

    /// <summary>Whether a file is one of the loaded ones.</summary>
    internal static bool Loads(this HashSet<string> loaded, string fullPath) => loaded.Contains(WithoutExtension(fullPath));

    private static IEnumerable<string> PathsIn(string text) => QuotedPath().Matches(text).Select(match => match.Groups["path"].Value);

    private static string ReadText(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : string.Empty;
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return string.Empty;
        }
    }

    private static string WithoutExtension(string path) => Path.ChangeExtension(path, null);

    // A path in quotes with at least one folder in it. A bare name such as "node:test" or "points" is a package or a word.
    [GeneratedRegex(@"(?<quote>['""`])(?<path>[\w.@-]+(?:/[\w.@-]+)+)\k<quote>")]
    private static partial Regex QuotedPath();
}
