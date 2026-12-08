using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Filename and content search, the search part of the file tools.</summary>
internal sealed partial class FileTools
{
    private const int MaxSearchLineLength = 240;

    // Only the start of a file is checked for a zero byte, the mark of a binary file.
    private const int BinaryCheckBytes = 8192;

    /// <summary>
    /// Finds files by glob (see <see cref="FileGlob"/>). A pattern with no slash matches file names anywhere under the folder
    /// ("*.cs"); one with a slash matches the path relative to it ("src/**/*.tsx").
    /// </summary>
    public string FindFiles(string pattern, string? path)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "Error: pattern must not be empty, for example \"*.cs\" or \"src/**/*.ts\".";
        }

        string root = storage.Resolve(path);
        string shown = storage.Show(path, root);
        storage.Audit("find_files");
        Regex matcher = FileGlob.ToRegex(pattern);
        bool matchWholePath = FileGlob.MatchesWholePath(pattern);
        var found = new List<string>();
        bool truncated = false;
        using (storage.Enter())
        {
            if (!storage.DirectoryExists(root))
            {
                return $"Error: directory not found{storage.Place}: {shown}";
            }

            foreach (FileToolEntry file in Walk(root))
            {
                string relative = storage.Relative(root, file.FullPath);
                if (!matcher.IsMatch(matchWholePath ? relative : file.Name))
                {
                    continue;
                }

                if (found.Count >= FileToolText.MaxFoundPaths)
                {
                    truncated = true;
                    break;
                }

                found.Add(relative);
            }
        }

        if (found.Count == 0)
        {
            return $"No files matching \"{pattern}\" under {shown}{storage.Place}.";
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);
        string result = string.Join("\n", found);
        return truncated ? result + $"\n\n[showing the first {FileToolText.MaxFoundPaths} matches - narrow the pattern or path]" : result;
    }

    /// <summary>
    /// Searches file contents with a regular expression, like grep -rn. Binary files, large files and dependency or build folders
    /// are skipped so the results are code rather than noise. A path that names one file searches that file.
    /// </summary>
    public string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return "Error: pattern must not be empty.";
        }

        if (!TryCompileSearchRegex(pattern, ignoreCase, out Regex? regex, out string? error))
        {
            return error!;
        }

        string resolved = storage.Resolve(path);
        string shown = storage.Show(path, resolved);
        storage.Audit("search_files");
        Regex? nameFilter = string.IsNullOrWhiteSpace(fileGlob) ? null : FileGlob.ToRegex(fileGlob);
        var matches = new List<string>();
        int filesWithMatches = 0;
        bool truncated = false;
        using (storage.Enter())
        {
            // A single file is shown by its name; the files of a folder by their path below it.
            IEnumerable<(FileToolEntry File, string Shown)> files;
            if (storage.FileExists(resolved))
            {
                string name = Path.GetFileName(resolved);
                files = [(new FileToolEntry(name, resolved, IsDirectory: false, IsLink: false), name)];
            }
            else if (storage.DirectoryExists(resolved))
            {
                files = Walk(resolved).Select(file => (file, storage.Relative(resolved, file.FullPath)));
            }
            else
            {
                return $"Error: path not found{storage.Place}: {shown}";
            }

            foreach ((FileToolEntry file, string fileShown) in files)
            {
                if (nameFilter is not null && !nameFilter.IsMatch(file.Name))
                {
                    continue;
                }

                if (ReadSearchableLines(file.FullPath) is not { } lines)
                {
                    continue;
                }

                if (!AppendFileMatches(regex!, fileShown, lines, matches, ref truncated, out bool fileHit))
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
        }

        if (matches.Count == 0)
        {
            return $"No matches for /{pattern}/ under {shown}{storage.Place}.";
        }

        string header = $"{matches.Count} match(es) in {filesWithMatches} file(s) under {shown}{storage.Place}:\n";
        string body = string.Join("\n", matches);
        return truncated
            ? header + body + $"\n\n[stopped at {FileToolText.MaxSearchMatches} matches - narrow the pattern, path or fileGlob]"
            : header + body;
    }

    // Walks the tree below root, folders in name order, so the dependency and build folders are never descended into, links are
    // never followed (a link could leave the project or loop) and secret files are never shown.
    private IEnumerable<FileToolEntry> Walk(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            if (storage.List(pending.Pop()) is not { } entries)
            {
                continue;
            }

            foreach (FileToolEntry folder in entries
                .Where(entry => entry is { IsDirectory: true, IsLink: false } && !WorkerPathRules.SkippedDirectories.Contains(entry.Name))
                .OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
            {
                pending.Push(folder.FullPath);
            }

            foreach (FileToolEntry file in entries
                .Where(entry => entry is { IsDirectory: false, IsLink: false } && storage.IsVisible(root, entry.FullPath))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }
    }

    // The lines of a file worth searching, or null for one that is too large, binary or unreadable.
    private string[]? ReadSearchableLines(string file)
    {
        if (storage.ReadSmallFile(file, FileToolText.MaxSearchFileBytes) is not { } bytes ||
            Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, BinaryCheckBytes)) >= 0)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().Split('\n');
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

    // Adds the matching lines of one file, each as "path:line: text". Sets truncated when the match cap is reached and reports
    // fileHit when this file contributed a match. Returns false when the expression runs out of time on a line.
    private static bool AppendFileMatches(Regex regex, string shownFile, string[] lines, List<string> matches, ref bool truncated, out bool fileHit)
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

            if (matches.Count >= FileToolText.MaxSearchMatches)
            {
                truncated = true;
                break;
            }

            fileHit = true;
            matches.Add($"{shownFile}:{i + 1}: {ShortLine(lines[i])}");
        }

        return true;
    }

    // A matching line as shown: without its line break, cut to MaxSearchLineLength and trimmed.
    private static string ShortLine(string line)
    {
        string text = line.TrimEnd('\r');
        if (text.Length > MaxSearchLineLength)
        {
            text = text[..MaxSearchLineLength] + "...";
        }

        return text.Trim();
    }
}
