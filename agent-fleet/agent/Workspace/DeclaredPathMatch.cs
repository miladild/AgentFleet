using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Whether a path a plan step declared (a file, a folder or a pattern) names a given file. The planning code and the worker workspace share the rule.</summary>
internal static class DeclaredPathMatch
{
    /// <summary>
    /// A declared path such as "test/*.test.ts" names every file it matches. Measured: a step that ran the tests named
    /// its files as that pattern, and the fleet looked for a file called "*.test.ts", so a check that passed all 22 tests
    /// failed three times and blocked the plan.
    /// </summary>
    public static bool IsPattern(string path) => path.IndexOfAny(['*', '?']) >= 0;

    /// <summary>
    /// Whether a declared path names this file: the file itself, a folder it is in, or a pattern it matches ("*" and "?"
    /// stay inside one folder, "**" crosses folders).
    /// </summary>
    public static bool Names(string declared, string path)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string trimmed = Path.TrimEndingDirectorySeparator(declared);
        if (IsPattern(trimmed))
        {
            return PatternRegex(trimmed).IsMatch(path.Replace('\\', '/'));
        }

        return string.Equals(trimmed, Path.TrimEndingDirectorySeparator(path), comparison) ||
               path.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>The regular expression that matches a declared pattern: "*" and "?" stay inside one folder, "**" crosses folders.</summary>
    /// <param name="pattern">The declared pattern.</param>
    internal static Regex PatternRegex(string pattern)
    {
        string normalized = pattern.Replace('\\', '/');
        var regex = new System.Text.StringBuilder("^");
        for (int index = 0; index < normalized.Length; index++)
        {
            char character = normalized[index];
            if (character == '*' && index + 1 < normalized.Length && normalized[index + 1] == '*')
            {
                // "**/" is any number of folders, none included.
                bool slash = index + 2 < normalized.Length && normalized[index + 2] == '/';
                regex.Append(slash ? "(?:.*/)?" : ".*");
                index += slash ? 2 : 1;
            }
            else
            {
                regex.Append(character switch
                {
                    '*' => "[^/]*",
                    '?' => "[^/]",
                    _ => Regex.Escape(character.ToString())
                });
            }
        }

        return new Regex(regex.Append('$').ToString(), (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant);
    }
}
