namespace AgentFleet;

/// <summary>
/// The rules for paths in a step baseline. A path on disk is stored relative to the project folder with '/' separators; a path
/// read back is untrusted, so it is refused when it is not relative, has a ".." or "." part, names a drive or a stream, or passes
/// through a link. Every function is pure apart from the link check, and none of them throws.
/// </summary>
internal static class StepBaselinePaths
{
    internal static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The project folder as a full path without a trailing separator, or null when it is empty or not a valid path.</summary>
    internal static string? FullRoot(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    internal static bool IsSha256Hex(string value) =>
        value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static bool IsInside(string root, string candidate)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return candidate.Length > prefix.Length && candidate.StartsWith(prefix, comparison);
    }

    // The full path of a relative path read from disk, or false. Accepts '/' and '\' as separators and nothing else special.
    internal static bool TryResolveInside(string root, string relative, out string full)
    {
        full = string.Empty;
        if (string.IsNullOrEmpty(relative) || relative.Any(char.IsControl) || relative.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            relative.StartsWith('/') || relative.StartsWith('\\') || Path.IsPathRooted(relative))
        {
            return false;
        }

        string[] parts = relative.Split(['/', '\\']);
        if (parts.Any(part => part is "" or "." or ".."))
        {
            return false;
        }

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(root, string.Join(Path.DirectorySeparatorChar, parts)));
            if (!IsInside(root, candidate) || LinkedPaths.HasLinkedPathComponent(root, candidate))
            {
                return false;
            }

            full = candidate;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool TryResolveAll(string root, IEnumerable<string>? relatives, ICollection<string> into)
    {
        foreach (string relative in relatives ?? Enumerable.Empty<string>())
        {
            if (!TryResolveInside(root, relative, out string full))
            {
                return false;
            }

            into.Add(full);
        }

        return true;
    }

    // The stored form of a full path inside the project: '/' separators, relative to the project folder.
    internal static bool TryRelative(string root, string full, out string relative)
    {
        relative = string.Empty;
        try
        {
            string candidate = Path.GetFullPath(full);
            if (!IsInside(root, candidate))
            {
                return false;
            }

            relative = Path.GetRelativePath(root, candidate).Replace('\\', '/');
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool TryRelativeAll(string root, IEnumerable<string>? fulls, out List<string>? relatives)
    {
        relatives = [];
        foreach (string full in fulls ?? Enumerable.Empty<string>())
        {
            if (!TryRelative(root, full, out string relative))
            {
                return false;
            }

            relatives.Add(relative);
        }

        return true;
    }

    internal static bool TryRelativeDictionary(string root, IReadOnlyDictionary<string, string>? contents, out Dictionary<string, string>? relatives)
    {
        relatives = [];
        foreach ((string full, string content) in contents ?? new Dictionary<string, string>())
        {
            if (!TryRelative(root, full, out string relative))
            {
                return false;
            }

            relatives[relative] = content;
        }

        return true;
    }

    // True when every stored path would be accepted when read back, so a path that a load would refuse is caught before saving.
    internal static bool AllReadBack(string root, IEnumerable<string>? relatives) =>
        (relatives ?? Enumerable.Empty<string>()).All(relative => TryResolveInside(root, relative, out _));
}
