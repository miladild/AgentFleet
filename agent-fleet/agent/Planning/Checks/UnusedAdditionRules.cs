using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds what a step added and nothing uses: a new function, class or variable of a script, and a new id of a page. A step's check can
/// pass with such parts in place, because no test looks at the page: a panel was drawn once that no code ever opened. The project is
/// searched by plain text, so a name that is mentioned anywhere outside the tests counts as used.
/// </summary>
internal static partial class UnusedAdditionRules
{
    private const long MaxFileBytes = 512 * 1024;

    // A name shorter than this is found by chance too often to say anything.
    private const int ShortestName = 3;

    private static readonly string[] ScriptExtensions = [".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx"];
    private static readonly string[] PageExtensions = [".html", ".htm"];
    // Where a use can stand: the scripts and pages, and the files that style or template them.
    private static readonly string[] UserExtensions = [.. ScriptExtensions, .. PageExtensions, ".css", ".scss", ".less", ".vue", ".svelte", ".json"];

    // A web framework calls these by their name, so no code of the project does.
    private static readonly HashSet<string> CalledByFrameworks = new(StringComparer.Ordinal)
    {
        "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "metadata", "viewport", "config", "dynamic", "dynamicParams", "revalidate",
        "fetchCache", "runtime", "preferredRegion", "maxDuration", "middleware", "loader", "action", "generateMetadata", "generateViewport",
        "generateStaticParams", "getServerSideProps", "getStaticProps", "getStaticPaths"
    };

    [GeneratedRegex(@"^[ \t]*(?:export[ \t]+)?(?:async[ \t]+)?(?:function[ \t]*\*?[ \t]*|const[ \t]+|let[ \t]+|var[ \t]+|class[ \t]+)(?<name>[A-Za-z_$][\w$]*)", RegexOptions.Multiline)]
    private static partial Regex ScriptDeclaration();

    [GeneratedRegex(@"\sid\s*=\s*[""'](?<name>[A-Za-z][\w-]*)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex PageId();

    /// <summary>One added name that nothing uses: the file it is in (relative, forward slashes), its line and the name.</summary>
    internal sealed record UnusedAddition(string File, int Line, string Name);

    /// <summary>Whether the rule reads this file: a script or a page that is no test, no generated file and no type declaration.</summary>
    internal static bool Reads(string file) =>
        HasExtension(file, ScriptExtensions, PageExtensions) && !TestPaths.IsTestPath(file) && !IncidentalFiles.IsIncidentalFile(file) &&
        !UnlistedFileRules.IsFleetOrDependencyPath(file) && !file.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);

    /// <summary>The names that the file declares now and that its earlier text does not hold; every name when the file is new (null).</summary>
    internal static IReadOnlyList<UnusedAddition> NewNames(string file, string text, string? before)
    {
        Regex declares = HasExtension(file, PageExtensions) ? PageId() : ScriptDeclaration();
        return [.. declares.Matches(text)
            .Select(match => new UnusedAddition(file, LineOf(text, match.Groups["name"].Index), match.Groups["name"].Value))
            .Where(added => added.Name.Length >= ShortestName && !CalledByFrameworks.Contains(added.Name) && (before is null || !Holds(before, added.Name)))
            .DistinctBy(added => added.Name)];
    }

    /// <summary>
    /// Those of the added names that stand only once in the project's code, the tests left out: in the place that declares them.
    /// </summary>
    internal static IReadOnlyList<UnusedAddition> Unused(string root, IReadOnlyList<UnusedAddition> added)
    {
        if (added.Count == 0)
        {
            return [];
        }

        Dictionary<string, int> uses = added.Select(addition => addition.Name).Distinct().ToDictionary(name => name, _ => 0, StringComparer.Ordinal);
        foreach ((string relative, string full) in ProjectSources.Files(root, UserExtensions))
        {
            if (TestPaths.IsTestPath(relative) || IncidentalFiles.IsIncidentalFile(relative) || ReadText(full) is not { } text)
            {
                continue;
            }

            foreach (string name in uses.Keys.Where(name => uses[name] < 2).ToArray())
            {
                uses[name] += Whole(name).Count(text);
            }
        }

        return [.. added.Where(addition => uses[addition.Name] == 1)];
    }

    private static bool Holds(string text, string name) => Whole(name).IsMatch(text);

    // The name as a whole word. A hyphen joins the words of an id, and ends the name of a script.
    private static Regex Whole(string name) => new(@"(?<![\w$-])" + Regex.Escape(name) + @"(?![\w$]|-\w)", RegexOptions.CultureInvariant);

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    private static bool HasExtension(string file, params string[][] extensions) =>
        extensions.Any(group => group.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));

    private static string? ReadText(string path)
    {
        try
        {
            return new FileInfo(path).Length > MaxFileBytes ? null : File.ReadAllText(path);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }
}
