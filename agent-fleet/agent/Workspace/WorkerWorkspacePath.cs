using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Path rules for the worker tools: which folders to check for links, and how a path given to a tool becomes one relative to the project.
/// </summary>
internal static class WorkerWorkspacePath
{
    /// <summary>
    /// Lists the path from the root down to the given path, one step at a time, so each folder on the way can be checked for links. A Windows drive root is not checked; the list starts below it.
    /// </summary>
    internal static string[] PathsForLinkCheck(string path, string platform)
    {
        if (!path.StartsWith("/", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Worker tool paths must be absolute on the remote machine.");

        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = "/";
        int start = 0;
        if (string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase) &&
            parts.Length > 0 && Regex.IsMatch(parts[0], "^[A-Za-z]:$", RegexOptions.CultureInvariant))
        {
            // Windows SFTP exposes drive roots as pseudo-directories such as /C:/. Stat the
            // real path components below that root; some servers list /C: but reject stat(/C:).
            current = $"/{parts[0]}/";
            start = 1;
        }

        var paths = new List<string>(parts.Length - start);
        for (int i = start; i < parts.Length; i++)
        {
            current = current.TrimEnd('/') + "/" + parts[i];
            paths.Add(current);
        }

        return paths.ToArray();
    }

    /// <summary>
    /// Converts a path given to a worker tool into a path relative to the project, under either the hub folder or the worker's staged folder. Throws when the path is absolute and outside both, or when its '..' parts climb out of the project.
    /// </summary>
    public static string RelativeToProject(string path, string hubRoot, string? remoteRoot = null)
    {
        string normalized = NormalizePath(path);
        string[] roots = remoteRoot is null ? [NormalizePath(hubRoot)] : [NormalizePath(hubRoot), NormalizePath(remoteRoot)];
        foreach (string root in roots)
        {
            StringComparison comparison = IsDriveRoot(root) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(normalized, root, comparison))
            {
                normalized = string.Empty;
                break;
            }

            if (normalized.StartsWith(root + "/", comparison))
            {
                normalized = normalized[(root.Length + 1)..];
                break;
            }
        }

        if (Regex.IsMatch(normalized, "^[A-Za-z]:/") || normalized.StartsWith("/", StringComparison.Ordinal))
            throw new WorkerPathRefusedException("Absolute paths outside the staged project are not available to worker tools.");

        var parts = new List<string>();
        foreach (string part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) throw new WorkerPathRefusedException("Path escapes the worker project workspace.");
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }

        return string.Join('/', parts);
    }

    private static string NormalizePath(string path)
    {
        string normalized = path.Trim().Replace('\\', '/').TrimEnd('/');
        return Regex.IsMatch(normalized, "^/[A-Za-z]:($|/)", RegexOptions.CultureInvariant)
            ? normalized[1..]
            : normalized;
    }

    private static bool IsDriveRoot(string path) => Regex.IsMatch(path, "^[A-Za-z]:($|/)", RegexOptions.CultureInvariant);
}
