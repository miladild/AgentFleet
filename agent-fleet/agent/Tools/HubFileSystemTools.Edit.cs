using System.Text;

namespace AgentFleet;

/// <summary>Exact-text edits to files on the hub, the edit part of the hub file tools.</summary>
internal static partial class HubFileSystemTools
{
    /// <summary>
    /// Replaces exact text in a file. That is far cheaper than rewriting a whole file to change a few lines, and it
    /// fails loudly instead of corrupting the file when the text is missing or appears more than once.
    /// </summary>
    public static async Task<string> EditFileAsync(
        string path,
        string oldText,
        string newText,
        bool? replaceAll,
        CancellationToken cancellationToken)
    {
        if (HubFrozenTestScope.Current?.Refusal(path) is { } frozenRefusal) return frozenRefusal;
        string resolved = ResolvePath(path);
        if (!File.Exists(resolved))
        {
            return $"Error: file not found: {resolved}. Use write_file to create a new file.";
        }

        if (string.IsNullOrEmpty(oldText))
        {
            return "Error: oldText must not be empty. Use write_file to create or fully replace a file.";
        }

        (string content, Encoding encoding) = await ReadTextFileAsync(resolved, cancellationToken);

        // Models write \n; a Windows file is usually \r\n, and an exact match would
        // otherwise fail on every multi-line edit.
        if (content.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = NormalizeToCrLf(oldText);
            newText = NormalizeToCrLf(newText);
        }

        var replacement = new ExactTextReplacement(oldText, newText, replaceAll);
        (PlannedEdit? edit, string? reply) = PlanAcceptedEdit(content, replacement, resolved, path);
        if (edit is null)
        {
            return reply!;
        }

        await File.WriteAllTextAsync(resolved, edit.Updated, encoding, cancellationToken);
        return EditedReply(resolved, content, edit);
    }

    // The edit to write, or the reply to give instead: the text is not there, is ambiguous, or the edit would change nothing.
    private static (PlannedEdit? Edit, string? Reply) PlanAcceptedEdit(
        string content,
        ExactTextReplacement replacement,
        string resolved,
        string path)
    {
        (PlannedEdit? edit, string? reply) = PlanEdit(content, replacement, resolved, path);
        if (edit is null)
        {
            return (null, reply);
        }

        if (edit.Updated == content)
        {
            return (null, UnchangedEditReply(path));
        }

        if (edit.Count > 1 && replacement.ReplaceAll != true)
        {
            return (null, AmbiguousEditReply(resolved, edit.Count));
        }

        return (edit, null);
    }

    private static string UnchangedEditReply(string path) =>
        $"Unchanged: this edit changes nothing in {path} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.";

    private static string AmbiguousEditReply(string resolved, int count) =>
        $"Error: oldText matches {count} places in {resolved}. Include more surrounding lines so it is " +
        "unique, or set replaceAll to true to change every match.";

    private static string EditedReply(string resolved, string content, PlannedEdit edit)
    {
        int firstLine = content.AsSpan(0, edit.FirstIndex).Count('\n') + 1;
        return edit.Count == 1
            ? $"Edited {resolved}: replaced 1 occurrence at line {firstLine}{edit.Note}."
            : $"Edited {resolved}: replaced {edit.Count} occurrences, the first at line {firstLine}.";
    }

    // The new text of a file, with the encoding to write it back in: the file's own byte order mark, if it had one.
    private static async Task<(string Content, Encoding Encoding)> ReadTextFileAsync(string resolved, CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(resolved, cancellationToken);
        Encoding encoding;
        string content;
        using (var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true))
        {
            content = await reader.ReadToEndAsync(cancellationToken);
            encoding = reader.CurrentEncoding;
        }

        // With no byte order mark the reader still reports Encoding.UTF8, which writes one: package.json came back
        // from an edit starting with one, and JSON.parse refuses that. Keep a file's mark only when it had one.
        if (!bytes.AsSpan().StartsWith(encoding.Preamble))
        {
            encoding = new UTF8Encoding(false);
        }

        return (content, encoding);
    }

    // What an edit will write: how many places it changes, where the first one starts and the whole new file text.
    private sealed record PlannedEdit(int Count, int FirstIndex, string Updated, string Note);

    // Finds where the edit goes. Returns the edit, or the reply to give instead when the text is not there or is ambiguous.
    private static (PlannedEdit? Edit, string? Reply) PlanEdit(string content, ExactTextReplacement replacement, string resolved, string path)
    {
        (string oldText, string newText, bool? replaceAll) = replacement;
        int count = CountOccurrences(content, oldText);
        if (count == 0)
        {
            // Only when the exact text is absent: a lenient match applies if it is the one place, and otherwise says where the text is.
            (int lenient, int start, int end) = EditMatching.FindLenient(content, oldText);
            if (lenient == 0)
            {
                return (null, EditMatching.NotFoundReply(resolved, path, content, oldText));
            }

            if (lenient > 1)
            {
                return (null, EditMatching.AmbiguousReply(resolved, lenient));
            }

            string lenientUpdated = string.Concat(content.AsSpan(0, start), newText, content.AsSpan(end));
            return (new PlannedEdit(1, start, lenientUpdated, ", " + EditMatching.LenientNote), null);
        }

        int firstIndex = content.IndexOf(oldText, StringComparison.Ordinal);
        string updated = replaceAll == true
            ? content.Replace(oldText, newText, StringComparison.Ordinal)
            : string.Concat(content.AsSpan(0, firstIndex), newText, content.AsSpan(firstIndex + oldText.Length));
        return (new PlannedEdit(count, firstIndex, updated, string.Empty), null);
    }

    private static string NormalizeToCrLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
