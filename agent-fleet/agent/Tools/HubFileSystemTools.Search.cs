using System.Text.RegularExpressions;

namespace AgentFleet;

internal static partial class HubFileSystemTools
{
    // Filename search by glob. A pattern with no slash matches file names anywhere
    // under the directory ("*.cs"); one with a slash matches the path relative to it
    // ("src/**/*.tsx").
    public static string FindFiles(string pattern, string? path)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "Error: pattern must not be empty, for example \"*.cs\" or \"src/**/*.ts\".";
        }

        string root = ResolvePath(string.IsNullOrWhiteSpace(path) ? "." : path);
        if (!Directory.Exists(root))
        {
            return $"Error: directory not found: {root}";
        }

        List<string> found = CollectMatchingFiles(root, pattern, out bool truncated);
        if (found.Count == 0)
        {
            return $"No files matching \"{pattern}\" under {root}.";
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);
        string result = string.Join("\n", found);
        return truncated ? result + $"\n\n[showing the first {MaxFoundPaths} matches - narrow the pattern or path]" : result;
    }

    // The paths, relative to root, of the files the glob matches, up to MaxFoundPaths. Sets truncated when there were more.
    private static List<string> CollectMatchingFiles(string root, string pattern, out bool truncated)
    {
        Regex matcher = GlobToRegex(pattern);
        bool matchWholePath = pattern.Contains('/') || pattern.Contains('\\');
        var found = new List<string>();
        truncated = false;
        foreach (string file in EnumerateFiles(root))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            string candidate = matchWholePath ? relative : Path.GetFileName(file);
            if (!matcher.IsMatch(candidate))
            {
                continue;
            }

            if (found.Count >= MaxFoundPaths)
            {
                truncated = true;
                break;
            }

            found.Add(relative);
        }

        return found;
    }

    // Content search (regular expression), like grep -rn. Skips binary files, big files
    // and dependency/build folders so results are code, not noise.
    public static string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return "Error: pattern must not be empty.";
        }

        if (!TryCompileSearchRegex(pattern, ignoreCase, out Regex? regex, out string? error))
        {
            return error!;
        }

        string resolved = ResolvePath(string.IsNullOrWhiteSpace(path) ? "." : path);
        if (!TryGetSearchFiles(resolved, out IEnumerable<string> files, out string displayRoot))
        {
            return $"Error: path not found: {resolved}";
        }

        Regex? nameFilter = string.IsNullOrWhiteSpace(fileGlob) ? null : GlobToRegex(fileGlob);
        IEnumerable<string> candidates = files.Where(file => nameFilter is null || nameFilter.IsMatch(Path.GetFileName(file)));
        var matches = new List<string>();
        if (!AppendMatchingFiles(candidates, regex!, displayRoot, matches, out int filesWithMatches, out bool truncated))
        {
            return "Error: the pattern took too long to match. Use a simpler regular expression.";
        }

        return FormatSearchResult(pattern, resolved, displayRoot, matches, filesWithMatches, truncated);
    }

    private static bool TryCompileSearchRegex(string pattern, bool? ignoreCase, out Regex? regex, out string? error)
    {
        try
        {
            regex = new Regex(
                pattern,
                (ignoreCase == true ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(2));
            error = null;
            return true;
        }
        catch (ArgumentException exception)
        {
            regex = null;
            error = $"Error: pattern is not a valid regular expression: {exception.Message}";
            return false;
        }
    }

    // Returns false when the regex times out on some line. Stops early once the match cap is reached.
    private static bool AppendMatchingFiles(
        IEnumerable<string> files,
        Regex regex,
        string displayRoot,
        List<string> matches,
        out int filesWithMatches,
        out bool truncated)
    {
        filesWithMatches = 0;
        truncated = false;

        foreach (string file in files)
        {
            if (!TryReadSearchable(file, out string[]? lines))
            {
                continue;
            }

            if (!AppendFileMatches(file, lines!, regex, displayRoot, matches, ref truncated, out bool fileHit))
            {
                return false;
            }

            if (fileHit)
            {
                filesWithMatches++;
            }

            if (truncated)
            {
                break;
            }
        }

        return true;
    }

    // A single file, or every readable file under a folder (enumerated lazily), and the folder the result paths are shown relative to.
    private static bool TryGetSearchFiles(string resolved, out IEnumerable<string> files, out string displayRoot)
    {
        if (File.Exists(resolved))
        {
            files = [resolved];
            displayRoot = Path.GetDirectoryName(resolved) ?? resolved;
            return true;
        }

        if (Directory.Exists(resolved))
        {
            files = EnumerateFiles(resolved);
            displayRoot = resolved;
            return true;
        }

        files = [];
        displayRoot = string.Empty;
        return false;
    }

    // Adds the matching lines of one file to matches, each as "path:line: text". Sets truncated when the match cap is
    // reached and reports fileHit when this file contributed a match. Returns false when the regex times out.
    private static bool AppendFileMatches(
        string file,
        string[] lines,
        Regex regex,
        string displayRoot,
        List<string> matches,
        ref bool truncated,
        out bool fileHit)
    {
        fileHit = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!TryIsMatch(regex, lines[i], out bool hit))
            {
                return false;
            }

            if (!hit)
            {
                continue;
            }

            if (matches.Count >= MaxSearchMatches)
            {
                truncated = true;
                break;
            }

            fileHit = true;
            matches.Add(FormatMatchLine(file, displayRoot, i, lines[i]));
        }

        return true;
    }

    // False when the regex ran out of its time limit on this line.
    private static bool TryIsMatch(Regex regex, string line, out bool hit)
    {
        try
        {
            hit = regex.IsMatch(line);
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            hit = false;
            return false;
        }
    }

    // "path:line: text", with the text trimmed and cut to MaxSearchLineLength.
    private static string FormatMatchLine(string file, string displayRoot, int lineIndex, string line)
    {
        string text = line.TrimEnd('\r');
        if (text.Length > MaxSearchLineLength)
        {
            text = text[..MaxSearchLineLength] + "...";
        }

        return $"{Path.GetRelativePath(displayRoot, file).Replace('\\', '/')}:{lineIndex + 1}: {text.Trim()}";
    }

    private static string FormatSearchResult(
        string pattern,
        string resolved,
        string displayRoot,
        List<string> matches,
        int filesWithMatches,
        bool truncated)
    {
        if (matches.Count == 0)
        {
            return $"No matches for /{pattern}/ under {resolved}.";
        }

        string header = $"{matches.Count} match(es) in {filesWithMatches} file(s) under {displayRoot}:\n";
        string body = string.Join("\n", matches);
        return truncated
            ? header + body + $"\n\n[stopped at {MaxSearchMatches} matches - narrow the pattern, path or fileGlob]"
            : header + body;
    }
}
