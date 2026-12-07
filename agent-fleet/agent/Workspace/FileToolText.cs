namespace AgentFleet;

/// <summary>
/// The text and limits that the hub file tools and the worker file tools share: the line-range slice of a read and the
/// caps on read, find and search output. Each side keeps its own reply wording and its own glob rules, because those
/// differ between the hub and the worker.
/// </summary>
internal static class FileToolText
{
    /// <summary>The most characters a read returns before the text is cut.</summary>
    internal const int MaxReadCharacters = 50_000;

    /// <summary>The most matching lines a content search returns.</summary>
    internal const int MaxSearchMatches = 100;

    /// <summary>The most paths a filename search lists.</summary>
    internal const int MaxFoundPaths = 300;

    /// <summary>Files larger than this are skipped by content search, so one huge file cannot stall a search.</summary>
    internal const long MaxSearchFileBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Cuts a file's text to the lines from <paramref name="startLine"/> to <paramref name="endLine"/> (1-based, both
    /// inclusive; a missing start is the first line and a missing end is the last) and puts a "[lines first-last of total]"
    /// header above them. The reply is an error instead when the start is past the last line or the end is before the start.
    /// </summary>
    /// <param name="content">The whole text of the file.</param>
    /// <param name="startLine">The first line to return, or null for the first line.</param>
    /// <param name="endLine">The last line to return, or null for the last line.</param>
    /// <param name="text">The header and the lines when the range is valid, otherwise the error reply.</param>
    /// <returns>True when the range is valid and <paramref name="text"/> holds the lines; false when it holds an error reply.</returns>
    internal static bool TrySliceLines(string content, int? startLine, int? endLine, out string text)
    {
        string[] lines = content.Split('\n');
        int first = Math.Max(startLine ?? 1, 1);
        int last = Math.Min(endLine ?? lines.Length, lines.Length);
        if (first > lines.Length)
        {
            text = $"Error: startLine {first} is past the end of the file ({lines.Length} lines).";
            return false;
        }

        if (last < first)
        {
            text = $"Error: endLine {last} is before startLine {first}.";
            return false;
        }

        string slice = string.Join("\n", lines[(first - 1)..last]).TrimEnd('\r');
        text = $"[lines {first}-{last} of {lines.Length}]\n" + slice;
        return true;
    }
}
