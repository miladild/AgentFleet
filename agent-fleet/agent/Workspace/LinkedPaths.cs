namespace AgentFleet;

/// <summary>
/// Tells whether a path, or a folder between it and the root it is checked against, is a link or a reparse point. Callers refuse
/// such a path rather than read or write through it.
/// </summary>
internal static class LinkedPaths
{
    /// <summary>
    /// Tells whether the path, or any folder between it and the root, is a link or reparse point. A path that cannot be checked counts as linked.
    /// </summary>
    internal static bool HasLinkedPathComponent(string root, string filePath)
    {
        try
        {
            if (new FileInfo(filePath).LinkTarget is not null || new DirectoryInfo(filePath).LinkTarget is not null ||
                ((File.Exists(filePath) || Directory.Exists(filePath)) &&
                 (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0))
            {
                return true;
            }

            string? directory = Path.GetDirectoryName(filePath);
            while (directory is not null && !string.Equals(directory, root, OperatingSystem.IsWindows()
                       ? StringComparison.OrdinalIgnoreCase
                       : StringComparison.Ordinal))
            {
                if (new DirectoryInfo(directory).LinkTarget is not null ||
                    (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                {
                    return true;
                }

                directory = Path.GetDirectoryName(directory);
            }

            return false;
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return true;
        }
    }
}
