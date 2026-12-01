namespace AgentFleet;

internal static partial class ProjectTools
{
    // Folders before files, each level sorted, dependency and build folders skipped. Stops at the line cap.
    private static void WalkFolders(string directory, int level, int maxDepth, List<string> lines, ref bool truncated)
    {
        if (truncated)
        {
            return;
        }

        string[] folders;
        string[] files;
        try
        {
            folders = Directory.GetDirectories(directory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();
            files = Directory.GetFiles(directory).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return;
        }

        string indent = new(' ', level * 2);
        foreach (string folder in folders)
        {
            string name = Path.GetFileName(folder);
            if (HubFileSystemTools.SkippedFolderNames.Contains(name))
            {
                continue;
            }

            if (!AddTreeLine(lines, ref truncated, $"{indent}{name}/" + (level + 1 >= maxDepth ? $" ({CountEntries(folder)})" : string.Empty)))
            {
                return;
            }

            if (level + 1 < maxDepth)
            {
                WalkFolders(folder, level + 1, maxDepth, lines, ref truncated);
            }
        }

        foreach (string file in files)
        {
            if (!AddTreeLine(lines, ref truncated, $"{indent}{Path.GetFileName(file)}"))
            {
                return;
            }
        }
    }

    private static bool AddTreeLine(List<string> lines, ref bool truncated, string line)
    {
        if (lines.Count >= MaxOverviewLines)
        {
            truncated = true;
            return false;
        }

        lines.Add(line);
        return true;
    }

    private static string CountEntries(string folder)
    {
        try
        {
            int files = Directory.EnumerateFiles(folder).Take(1000).Count();
            int folders = Directory.EnumerateDirectories(folder).Take(1000).Count();
            return $"{files} files, {folders} folders";
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return "not readable";
        }
    }
}
