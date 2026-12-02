using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Folder listing for the hub file tools, with the folder walk and glob matching that the search part also uses.</summary>
internal static partial class HubFileSystemTools
{
    /// <summary>
    /// Lists a folder's entries, folders first, each folder marked with a trailing slash. An empty folder gets a
    /// one-line note instead of an empty reply.
    /// </summary>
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
            catch (Exception exception) when (FileErrors.IsExpected(exception))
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
            if (info.Length > FileToolText.MaxSearchFileBytes)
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
        catch (Exception exception) when (FileErrors.IsExpected(exception))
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
        return new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // Appends the regex for the wildcard starting at index and returns the index of its last character.
    private static int AppendStar(StringBuilder pattern, string glob, int index)
    {
        if (index + 1 >= glob.Length || glob[index + 1] != '*')
        {
            pattern.Append("[^/]*");
            return index;
        }

        // "**/" also matches zero folders, so "src/**/x.ts" finds "src/x.ts".
        if (index + 2 < glob.Length && glob[index + 2] == '/')
        {
            pattern.Append("(?:.*/)?");
            return index + 2;
        }

        pattern.Append(".*");
        return index + 1;
    }
}
