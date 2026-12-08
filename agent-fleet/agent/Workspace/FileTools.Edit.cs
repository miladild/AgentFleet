using System.Text;

namespace AgentFleet;

/// <summary>Exact-text edits, the edit part of the file tools.</summary>
internal sealed partial class FileTools
{
    /// <summary>
    /// Replaces exact text in a file. That is far cheaper than rewriting a whole file to change a few lines, and it fails loudly
    /// instead of corrupting the file when the text is missing or appears more than once. The whole file is edited, not the
    /// cut-off text a read returns, and its byte order mark and line breaks are kept.
    /// </summary>
    public async Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken)
    {
        if (storage.RefuseChange(path) is { } refusal) return refusal;
        if (string.IsNullOrEmpty(oldText))
        {
            return "Error: oldText must not be empty. Use write_file to create or fully replace a file.";
        }

        string resolved = storage.Resolve(path);
        string shown = storage.Show(path, resolved);
        storage.Audit("edit_file");
        using IDisposable held = await storage.EnterAsync(cancellationToken);
        if (!storage.FileExists(resolved) || await storage.ReadBytesAsync(resolved, cancellationToken) is not { } bytes)
        {
            return $"Error: file not found{storage.Place}: {shown}. Use write_file to create a new file.";
        }

        (string content, Encoding encoding) = await DecodeAsync(bytes, cancellationToken);

        // Models write \n; a Windows file is usually \r\n, and an exact match would otherwise fail on every multi-line edit.
        if (content.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = NormalizeToCrLf(oldText);
            newText = NormalizeToCrLf(newText);
        }

        var replacement = new ExactTextReplacement(oldText, newText, replaceAll);
        (PlannedEdit? edit, string? reply) = PlanAcceptedEdit(content, replacement, shown, path);
        if (edit is null)
        {
            return reply!;
        }

        await storage.WriteBytesAsync(resolved, [.. encoding.GetPreamble(), .. encoding.GetBytes(edit.Updated)], cancellationToken);
        int firstLine = content.AsSpan(0, edit.FirstIndex).Count('\n') + 1;
        return edit.Count == 1
            ? $"Edited {shown}{storage.Place}: replaced 1 occurrence at line {firstLine}{edit.Note}."
            : $"Edited {shown}{storage.Place}: replaced {edit.Count} occurrences, the first at line {firstLine}.";
    }

    // The edit to write, or the reply to give instead: the text is not there, is ambiguous, or the edit would change nothing.
    private static (PlannedEdit? Edit, string? Reply) PlanAcceptedEdit(string content, ExactTextReplacement replacement, string shown, string path)
    {
        (PlannedEdit? edit, string? reply) = PlanEdit(content, replacement, shown, path);
        if (edit is null)
        {
            return (null, reply);
        }

        if (edit.Updated == content)
        {
            return (null, $"Unchanged: this edit changes nothing in {path} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.");
        }

        if (edit.Count > 1 && replacement.ReplaceAll != true)
        {
            return (null, $"Error: oldText matches {edit.Count} places in {shown}. Include more surrounding lines so it is " +
                "unique, or set replaceAll to true to change every match.");
        }

        return (edit, null);
    }

    // The text of a file and the encoding to write it back in: the file's own byte order mark, if it had one.
    private static async Task<(string Content, Encoding Encoding)> DecodeAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        Encoding encoding;
        string content;
        using (var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true))
        {
            content = await reader.ReadToEndAsync(cancellationToken);
            encoding = reader.CurrentEncoding;
        }

        // With no byte order mark the reader still reports Encoding.UTF8, which writes one: package.json came back from an edit
        // starting with one, and JSON.parse refuses that. Keep a file's mark only when it had one.
        if (!bytes.AsSpan().StartsWith(encoding.Preamble))
        {
            encoding = new UTF8Encoding(false);
        }

        return (content, encoding);
    }

    // What an edit will write: how many places it changes, where the first one starts and the whole new file text.
    private sealed record PlannedEdit(int Count, int FirstIndex, string Updated, string Note);

    // Finds where the edit goes. Returns the edit, or the reply to give instead when the text is not there or is ambiguous.
    private static (PlannedEdit? Edit, string? Reply) PlanEdit(string content, ExactTextReplacement replacement, string shown, string path)
    {
        (string oldText, string newText, bool? replaceAll) = replacement;
        int count = CountOccurrences(content, oldText);
        if (count == 0)
        {
            // Only when the exact text is absent: a lenient match applies if it is the one place, and otherwise says where the text is.
            (int lenient, int start, int end) = EditMatching.FindLenient(content, oldText);
            if (lenient == 0)
            {
                return (null, EditMatching.NotFoundReply(shown, path, content, oldText));
            }

            if (lenient > 1)
            {
                return (null, EditMatching.AmbiguousReply(shown, lenient));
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
