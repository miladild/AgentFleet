using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Direct, unsandboxed file access on the hub's own local filesystem - unlike
/// DockerSandboxExecutor, there is no container boundary here. Deliberately
/// unrestricted (no path allowlist) per explicit user choice; the only limit is
/// whatever the backend process's own OS-level permissions allow.
/// </summary>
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

internal static class HubFileSystemTools
{
    private const int MaxReadCharacters = 50_000;
    private const int MaxSearchMatches = 100;
    private const int MaxFoundPaths = 300;
    private const int MaxSearchLineLength = 240;
    private const long MaxSearchFileBytes = 2 * 1024 * 1024;

    // Directories nobody wants search results from: dependency and build output.
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".next", "dist", "build", "out", ".venv", "venv",
        "__pycache__", ".idea", ".vs", "target", "coverage"
    };

    /// <summary>Dependency and build folders the file tools never descend into.</summary>
    internal static IReadOnlySet<string> SkippedFolderNames => SkippedDirectories;

    /// <summary>A path as every hub tool reads it: absolute as given, relative to FLEET_FILES_ROOT or the working folder.</summary>
    internal static string Resolve(string path) => Path.GetFullPath(ResolvePath(path));

    /// <summary>A path as given, relative to FLEET_FILES_ROOT or the working folder, for a name that GetFullPath cannot resolve.</summary>
    internal static string ResolveAsGiven(string path) => ResolvePath(path);

    public static async Task<string> ReadFileAsync(
        string path,
        int? startLine,
        int? endLine,
        CancellationToken cancellationToken)
    {
        string resolved = ResolvePath(path);
        if (!File.Exists(resolved))
        {
            return $"Error: file not found: {resolved}";
        }

        string content = await File.ReadAllTextAsync(resolved, cancellationToken);

        if (startLine is not null || endLine is not null)
        {
            string[] lines = content.Split('\n');
            int first = Math.Max(startLine ?? 1, 1);
            int last = Math.Min(endLine ?? lines.Length, lines.Length);
            if (first > lines.Length)
            {
                return $"Error: startLine {first} is past the end of the file ({lines.Length} lines).";
            }

            if (last < first)
            {
                return $"Error: endLine {last} is before startLine {first}.";
            }

            string slice = string.Join("\n", lines[(first - 1)..last]).TrimEnd('\r');
            string header = $"[lines {first}-{last} of {lines.Length}]\n";
            return Truncate(header + slice, resolved, content.Length);
        }

        return Truncate(content, resolved, content.Length);
    }

    public static async Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (HubFrozenTestScope.Current?.Refusal(path) is { } frozenRefusal) return frozenRefusal;
        string resolved = ResolvePath(path);
        if (File.Exists(resolved) && await File.ReadAllTextAsync(resolved, cancellationToken) == content)
        {
            return $"Unchanged: {path} already has exactly this content; nothing was written. Run the tests with run_command to see what actually fails.";
        }

        string? directory = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(resolved, content, cancellationToken);
        return $"Wrote {content.Length} characters to {resolved}";
    }

    // Exact-text replacement. Far cheaper than rewriting a whole file to change a few
    // lines, and it fails loudly instead of silently corrupting the file when the text
    // is not there or is ambiguous.
    public static async Task<string> EditFileAsync(
        string path,
        string oldText,
        string newText,
        bool? replaceAll,
        CancellationToken cancellationToken)
    {
        if (HubFrozenTestScope.Current?.Refusal(path) is { } frozenRefusal) return frozenRefusal;
        string resolved = ResolvePath(path);
        if (!File.Exists(resolved))
        {
            return $"Error: file not found: {resolved}. Use write_file to create a new file.";
        }

        if (string.IsNullOrEmpty(oldText))
        {
            return "Error: oldText must not be empty. Use write_file to create or fully replace a file.";
        }

        byte[] bytes = await File.ReadAllBytesAsync(resolved, cancellationToken);
        Encoding encoding;
        string content;
        using (var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true))
        {
            content = await reader.ReadToEndAsync(cancellationToken);
            encoding = reader.CurrentEncoding;
        }

        // With no byte order mark the reader still reports Encoding.UTF8, which writes one: package.json came back
        // from an edit starting with one, and JSON.parse refuses that. Keep a file's mark only when it had one.
        if (!bytes.AsSpan().StartsWith(encoding.Preamble))
        {
            encoding = new UTF8Encoding(false);
        }

        // Models write \n; a Windows file is usually \r\n, and an exact match would
        // otherwise fail on every multi-line edit.
        if (content.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = NormalizeToCrLf(oldText);
            newText = NormalizeToCrLf(newText);
        }

        int count = CountOccurrences(content, oldText);
        string note = string.Empty;
        int firstIndex;
        string updated;
        if (count == 0)
        {
            // Only when the exact text is absent: a lenient match applies if it is the one place, and otherwise says where the text is.
            (int lenient, int start, int end) = EditMatching.FindLenient(content, oldText);
            if (lenient == 0)
            {
                return EditMatching.NotFoundReply(resolved, path, content, oldText);
            }

            if (lenient > 1)
            {
                return EditMatching.AmbiguousReply(resolved, lenient);
            }

            count = 1;
            firstIndex = start;
            updated = string.Concat(content.AsSpan(0, start), newText, content.AsSpan(end));
            note = ", " + EditMatching.LenientNote;
        }
        else
        {
            firstIndex = content.IndexOf(oldText, StringComparison.Ordinal);
            updated = replaceAll == true
                ? content.Replace(oldText, newText, StringComparison.Ordinal)
                : string.Concat(content.AsSpan(0, firstIndex), newText, content.AsSpan(firstIndex + oldText.Length));
        }

        int firstLine = content.AsSpan(0, firstIndex).Count('\n') + 1;

        if (updated == content)
        {
            return $"Unchanged: this edit changes nothing in {path} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.";
        }

        if (count > 1 && replaceAll != true)
        {
            return $"Error: oldText matches {count} places in {resolved}. Include more surrounding lines so it is " +
                "unique, or set replaceAll to true to change every match.";
        }

        await File.WriteAllTextAsync(resolved, updated, encoding, cancellationToken);
        return count == 1
            ? $"Edited {resolved}: replaced 1 occurrence at line {firstLine}{note}."
            : $"Edited {resolved}: replaced {count} occurrences, the first at line {firstLine}.";
    }

    public static string ListDirectory(string path)
    {
        string resolved = ResolvePath(path);
        if (!Directory.Exists(resolved))
        {
            return $"Error: directory not found: {resolved}";
        }

        var entries = new List<string>();
        foreach (string dir in Directory.EnumerateDirectories(resolved).OrderBy(d => d))
        {
            entries.Add($"{Path.GetFileName(dir)}/");
        }
        foreach (string file in Directory.EnumerateFiles(resolved).OrderBy(f => f))
        {
            entries.Add(Path.GetFileName(file));
        }

        return entries.Count == 0 ? "(empty directory)" : string.Join("\n", entries);
    }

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

        Regex matcher = GlobToRegex(pattern);
        bool matchWholePath = pattern.Contains('/') || pattern.Contains('\\');

        var found = new List<string>();
        bool truncated = false;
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

        if (found.Count == 0)
        {
            return $"No files matching \"{pattern}\" under {root}.";
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);
        string result = string.Join("\n", found);
        return truncated ? result + $"\n\n[showing the first {MaxFoundPaths} matches - narrow the pattern or path]" : result;
    }

    // Content search (regular expression), like grep -rn. Skips binary files, big files
    // and dependency/build folders so results are code, not noise.
    public static string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return "Error: pattern must not be empty.";
        }

        Regex regex;
        try
        {
            regex = CompileSearchRegex(pattern, ignoreCase);
        }
        catch (ArgumentException exception)
        {
            return $"Error: pattern is not a valid regular expression: {exception.Message}";
        }

        string resolved = ResolvePath(string.IsNullOrWhiteSpace(path) ? "." : path);
        if (!TryGetSearchFiles(resolved, out IEnumerable<string> files, out string displayRoot))
        {
            return $"Error: path not found: {resolved}";
        }

        Regex? nameFilter = string.IsNullOrWhiteSpace(fileGlob) ? null : GlobToRegex(fileGlob);
        var matches = new List<string>();
        int filesWithMatches = 0;
        bool truncated = false;

        foreach (string file in files)
        {
            if (nameFilter is not null && !nameFilter.IsMatch(Path.GetFileName(file)))
            {
                continue;
            }

            if (!TryReadSearchable(file, out string[]? lines))
            {
                continue;
            }

            if (!AppendFileMatches(file, lines!, regex, displayRoot, matches, ref truncated, out bool fileHit))
            {
                return "Error: the pattern took too long to match. Use a simpler regular expression.";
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

        return FormatSearchResult(pattern, resolved, displayRoot, matches, filesWithMatches, truncated);
    }

    private static Regex CompileSearchRegex(string pattern, bool? ignoreCase) => new Regex(
        pattern,
        (ignoreCase == true ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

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
            bool hit;
            try
            {
                hit = regex.IsMatch(lines[i]);
            }
            catch (RegexMatchTimeoutException)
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
            string text = lines[i].TrimEnd('\r');
            if (text.Length > MaxSearchLineLength)
            {
                text = text[..MaxSearchLineLength] + "...";
            }

            matches.Add($"{Path.GetRelativePath(displayRoot, file).Replace('\\', '/')}:{i + 1}: {text.Trim()}");
        }

        return true;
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

    // Relative paths resolve against the project folder of a plan session that reads on the hub (HubProjectFolderScope), else
    // FLEET_FILES_ROOT if set, otherwise the backend's own working directory - absolute paths are used exactly as given either way.
    private static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        string root = HubProjectFolderScope.Current ?? Environment.GetEnvironmentVariable("FLEET_FILES_ROOT") ?? Directory.GetCurrentDirectory();
        return Path.Combine(root, path);
    }

    private static string Truncate(string content, string resolved, int totalCharacters)
    {
        if (content.Length <= MaxReadCharacters)
        {
            return content;
        }

        return content[..MaxReadCharacters] +
            $"\n\n[truncated: {resolved} is {totalCharacters} characters, showing the first {MaxReadCharacters}. " +
            "Use startLine and endLine to read the rest.]";
    }

    private static string NormalizeToCrLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    // Walks the tree ourselves so skipped folders are never descended into (a plain
    // recursive EnumerateFiles would still walk all of node_modules).
    private static IEnumerable<string> EnumerateFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            IEnumerable<string> subdirectories;
            IEnumerable<string> files;
            try
            {
                subdirectories = Directory.EnumerateDirectories(directory);
                files = Directory.EnumerateFiles(directory);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (string subdirectory in subdirectories.OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (!SkippedDirectories.Contains(Path.GetFileName(subdirectory)))
                {
                    pending.Push(subdirectory);
                }
            }

            foreach (string file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }
    }

    private static bool TryReadSearchable(string file, out string[]? lines)
    {
        lines = null;
        try
        {
            var info = new FileInfo(file);
            if (info.Length > MaxSearchFileBytes)
            {
                return false;
            }

            byte[] head = new byte[Math.Min(8192, (int)info.Length)];
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int read = stream.Read(head, 0, head.Length);
                if (Array.IndexOf(head, (byte)0, 0, read) >= 0)
                {
                    return false;
                }
            }

            lines = File.ReadAllText(file).Split('\n');
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    // ** crosses folders, * and ? stay inside one path segment.
    private static Regex GlobToRegex(string glob)
    {
        string normalized = glob.Replace('\\', '/');
        var pattern = new StringBuilder("^");
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c == '*')
            {
                if (i + 1 < normalized.Length && normalized[i + 1] == '*')
                {
                    i++;
                    // "**/" also matches zero folders, so "src/**/x.ts" finds "src/x.ts".
                    if (i + 1 < normalized.Length && normalized[i + 1] == '/')
                    {
                        i++;
                        pattern.Append("(?:.*/)?");
                    }
                    else
                    {
                        pattern.Append(".*");
                    }
                }
                else
                {
                    pattern.Append("[^/]*");
                }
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
        return new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
