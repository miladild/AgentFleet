namespace AgentFleet;

internal static partial class FailureLocation
{
    private static string SourceLine(string[] lines, int line) => Cut(lines[line - 1].Trim());

    private static string Cut(string text) => text.Length > MaxLineCharacters ? text[..MaxLineCharacters] + " ..." : text;

    private static (string Path, int Line, string[] Lines)? Read(string root, string path, int line)
    {
        string[] parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (line < 1 || parts.Any(part => part is ".." or "."))
        {
            return null;
        }

        for (int start = 0; start < parts.Length; start++)
        {
            string relative = string.Join(Path.DirectorySeparatorChar, parts[start..]);
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(root, relative));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full) ||
                LinkedPaths.HasLinkedPathComponent(root, full))
            {
                continue;
            }

            try
            {
                if (new FileInfo(full).Length > MaxFileBytes)
                {
                    return null;
                }

                string[] lines = File.ReadAllLines(full);
                if (line > lines.Length || lines[line - 1].Trim().Length == 0)
                {
                    return null;
                }

                return (string.Join('/', parts[start..]), line, lines);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }
}
