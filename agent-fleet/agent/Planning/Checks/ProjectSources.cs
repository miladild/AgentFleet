namespace AgentFleet;

/// <summary>Lists the source files of a project for the rules that search it by plain text.</summary>
internal static class ProjectSources
{
    private static readonly string[] SkippedFolders = ["node_modules", ".git"];

    /// <summary>
    /// The files with one of the extensions under the project, outside dependency and version-control folders, links and anything
    /// that is not a file, sorted by their path with forward slashes.
    /// </summary>
    internal static List<(string Relative, string Full)> Files(string root, IReadOnlyCollection<string> extensions)
    {
        var files = new List<(string Relative, string Full)>();
        var folders = new Stack<string>();
        folders.Push(root);
        while (folders.Count > 0)
        {
            foreach (FileSystemInfo entry in EntriesOf(folders.Pop()))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (entry is DirectoryInfo folder)
                {
                    if (!SkippedFolders.Contains(folder.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        folders.Push(folder.FullName);
                    }
                }
                else if (entry is FileInfo file && extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                {
                    files.Add((Path.GetRelativePath(root, file.FullName).Replace('\\', '/'), file.FullName));
                }
            }
        }

        files.Sort((first, second) => StringComparer.Ordinal.Compare(first.Relative, second.Relative));
        return files;
    }

    // A folder that cannot be listed holds nothing the rules can use.
    private static FileSystemInfo[] EntriesOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).GetFileSystemInfos();
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return [];
        }
    }
}
