using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The glob patterns of the file tools, read the same way on the hub and on a worker. "*" matches any run of characters inside
/// one path segment, "?" matches exactly one character that is not a slash, "**/" matches zero or more whole folders (so
/// "src/**/x.ts" finds "src/x.ts" as well as "src/a/b/x.ts"), and any other "**" matches across folders. A backslash is read as
/// a slash, every other character stands for itself, and case is ignored.
/// </summary>
internal static class FileGlob
{
    /// <summary>
    /// The regular expression for a glob, anchored at both ends. It runs without backtracking, so a pattern with many stars
    /// cannot stall a search on a long name.
    /// </summary>
    /// <param name="glob">The glob, for example "*.cs" or "src/**/*.tsx".</param>
    /// <returns>A case-insensitive expression that matches the whole name or path.</returns>
    internal static Regex ToRegex(string glob)
    {
        string normalized = glob.Replace('\\', '/');
        var pattern = new StringBuilder("^");
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c == '*')
            {
                i = AppendStar(pattern, normalized, i);
            }
            else if (c == '?')
            {
                pattern.Append("[^/]");
            }
            else
            {
                pattern.Append(Regex.Escape(c.ToString()));
            }
        }

        pattern.Append('$');
        return new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    /// <summary>
    /// Tells whether a pattern names a path rather than a file name: one with a slash (or a backslash) is matched against the
    /// path below the searched folder, any other against the file name alone.
    /// </summary>
    internal static bool MatchesWholePath(string glob) => glob.Contains('/') || glob.Contains('\\');

    // Appends the expression for the wildcard starting at index and returns the index of its last character.
    private static int AppendStar(StringBuilder pattern, string glob, int index)
    {
        if (index + 1 >= glob.Length || glob[index + 1] != '*')
        {
            pattern.Append("[^/]*");
            return index;
        }

        if (index + 2 < glob.Length && glob[index + 2] == '/')
        {
            pattern.Append("(?:.*/)?");
            return index + 2;
        }

        pattern.Append(".*");
        return index + 1;
    }
}
