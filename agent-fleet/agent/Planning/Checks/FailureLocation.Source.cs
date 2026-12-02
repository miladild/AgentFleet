namespace AgentFleet;

/// <summary>
/// Reads the source line that a stack frame names, staying inside the project root and clipping long lines.
/// </summary>
internal static partial class FailureLocation
{
    private static string SourceLine(string[] lines, int line) => Cut(lines[line - 1].Trim());

    private static string Cut(string text) => TextClip.Cut(text, MaxLineCharacters, " ...");

    private static (string Path, int Line, string[] Lines)? Read(string root, string path, int line)
    {
        string[] parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (line < 1 || parts.Any(part => part is ".." or "."))
        {
            return null;
        }

        for (int start = 0; start < parts.Length; start++)
        {
            string[] tail = parts[start..];
            if (FileUnderRoot(root, tail) is not { } full)
            {
                continue;
            }

            if (LinesAt(full, line) is not { } lines)
            {
                return null;
            }

            return (string.Join('/', tail), line, lines);
        }

        return null;
    }

    private static string? FileUnderRoot(string root, string[] parts)
    {
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, string.Join(Path.DirectorySeparatorChar, parts)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        bool inside = full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return inside && File.Exists(full) && !LinkedPaths.HasLinkedPathComponent(root, full) ? full : null;
    }

    private static string[]? LinesAt(string full, int line)
    {
        try
        {
            if (new FileInfo(full).Length > MaxFileBytes)
            {
                return null;
            }

            string[] lines = File.ReadAllLines(full);
            return line > lines.Length || lines[line - 1].Trim().Length == 0 ? null : lines;
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }
}
