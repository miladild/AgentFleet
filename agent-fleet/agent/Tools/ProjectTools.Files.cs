namespace AgentFleet;

/// <summary>
/// Project file operations the model can call. The class is split across several files; this part moves and deletes.
/// </summary>
internal static partial class ProjectTools
{
    /// <summary>
    /// Moves or renames a file or folder. A file moved onto an existing folder lands inside it. An existing target is
    /// replaced only when overwrite is true, and only for files.
    /// </summary>
    public static string MoveFile(string source, string destination, bool? overwrite)
    {
        if (HubFrozenTestScope.Current?.CoveringRefusal(source, destination) is { } frozenRefusal) return frozenRefusal;
        string from = HubFileSystemTools.Resolve(source);
        string to = HubFileSystemTools.Resolve(destination);
        bool isFile = File.Exists(from);
        if (!isFile && !Directory.Exists(from))
        {
            return $"Error: not found: {from}";
        }

        if (Directory.Exists(to) && isFile)
        {
            to = Path.Combine(to, Path.GetFileName(from));
        }

        if ((File.Exists(to) || Directory.Exists(to)) && overwrite != true)
        {
            return $"Error: {to} already exists. Pass overwrite true to replace it (files only).";
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (isFile)
            {
                File.Move(from, to, overwrite == true);
            }
            else
            {
                Directory.Move(from, to);
            }
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return $"Error: could not move {from}: {exception.Message}";
        }

        return $"Moved {from} to {to}.";
    }

    /// <summary>Deletes one file, or an empty folder. A folder with contents is refused: that is a bigger decision.</summary>
    public static string DeleteFile(string path)
    {
        if (HubFrozenTestScope.Current?.CoveringRefusal(path) is { } frozenRefusal) return frozenRefusal;
        string target = HubFileSystemTools.Resolve(path);
        try
        {
            if (File.Exists(target))
            {
                File.Delete(target);
                return $"Deleted {target}.";
            }

            if (Directory.Exists(target))
            {
                if (Directory.EnumerateFileSystemEntries(target).Any())
                {
                    return $"Error: {target} is a folder that is not empty. delete_file removes single files and empty folders only; " +
                           "ask the user before removing a whole folder.";
                }

                Directory.Delete(target);
                return $"Deleted the empty folder {target}.";
            }
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return $"Error: could not delete {target}: {exception.Message}";
        }

        return $"Error: not found: {target}";
    }
}
