using System.Text;

namespace AgentFleet;

internal static partial class HubFileSystemTools
{
    // Exact-text replacement. Far cheaper than rewriting a whole file to change a few
    // lines, and it fails loudly instead of silently corrupting the file when the text
    // is not there or is ambiguous.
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

        // Models write \n; a Windows file is usually \r\n, and an exact match would
        // otherwise fail on every multi-line edit.
        if (content.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = NormalizeToCrLf(oldText);
            newText = NormalizeToCrLf(newText);
        }

        int count = CountOccurrences(content, oldText);
        string note = string.Empty;
        int firstIndex;
        string updated;
        if (count == 0)
        {
            // Only when the exact text is absent: a lenient match applies if it is the one place, and otherwise says where the text is.
            (int lenient, int start, int end) = EditMatching.FindLenient(content, oldText);
            if (lenient == 0)
            {
                return EditMatching.NotFoundReply(resolved, path, content, oldText);
            }

            if (lenient > 1)
            {
                return EditMatching.AmbiguousReply(resolved, lenient);
            }

            count = 1;
            firstIndex = start;
            updated = string.Concat(content.AsSpan(0, start), newText, content.AsSpan(end));
            note = ", " + EditMatching.LenientNote;
        }
        else
        {
            firstIndex = content.IndexOf(oldText, StringComparison.Ordinal);
            updated = replaceAll == true
                ? content.Replace(oldText, newText, StringComparison.Ordinal)
                : string.Concat(content.AsSpan(0, firstIndex), newText, content.AsSpan(firstIndex + oldText.Length));
        }

        int firstLine = content.AsSpan(0, firstIndex).Count('\n') + 1;

        if (updated == content)
        {
            return $"Unchanged: this edit changes nothing in {path} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.";
        }

        if (count > 1 && replaceAll != true)
        {
            return $"Error: oldText matches {count} places in {resolved}. Include more surrounding lines so it is " +
                "unique, or set replaceAll to true to change every match.";
        }

        await File.WriteAllTextAsync(resolved, updated, encoding, cancellationToken);
        return count == 1
            ? $"Edited {resolved}: replaced 1 occurrence at line {firstLine}{note}."
            : $"Edited {resolved}: replaced {count} occurrences, the first at line {firstLine}.";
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
