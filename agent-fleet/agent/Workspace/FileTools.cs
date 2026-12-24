using System.Text;

namespace AgentFleet;

/// <summary>
/// The file tools a model calls (read, write, edit, list, find and search), written once for the hub and every worker so a model
/// gets the same behaviour, limits and reply text on either. The storage decides where files are and which paths are allowed.
/// </summary>
internal sealed partial class FileTools(IFileToolStorage storage)
{
    // A file the tools write is UTF-8 without a byte order mark.
    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>
    /// Reads a text file, or only the lines from startLine to endLine. A very long result is cut, with a note on how to read the
    /// rest, so one read cannot flood the model's context.
    /// </summary>
    public async Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken)
    {
        string resolved = storage.Resolve(path);
        storage.Audit("read_file");
        using IDisposable held = await storage.EnterAsync(cancellationToken);
        if (!storage.FileExists(resolved))
        {
            return $"Error: file not found{storage.Place}: {storage.Show(path, resolved)}";
        }

        string content = await ReadTextAsync(resolved, cancellationToken);
        string shown = content;
        if ((startLine is not null || endLine is not null) && !FileToolText.TrySliceLines(content, startLine, endLine, out shown))
        {
            return shown;
        }

        return TextClip.Cut(shown, FileToolText.MaxReadCharacters,
            $"\n\n[truncated: {storage.Show(path, resolved)} is {content.Length} characters, showing the first {FileToolText.MaxReadCharacters}. " +
            "Use startLine and endLine to read the rest.]");
    }

    /// <summary>
    /// Writes a file, creating its folder when needed. When the file already holds exactly this content nothing is written, and
    /// the reply says so, so a repeated write is not taken for a change. A frozen test file is refused.
    /// </summary>
    public async Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (storage.RefuseChange(path) is { } refusal) return refusal;
        string resolved = storage.Resolve(path);
        storage.Audit("write_file");
        using IDisposable held = await storage.EnterAsync(cancellationToken);
        string? existing = storage.FileExists(resolved) ? await ReadTextAsync(resolved, cancellationToken) : null;
        content = WithLineBreaksOf(existing, content);
        if (existing == content)
        {
            return $"Unchanged: {path} already has exactly this content; nothing was written. Run the tests with run_command to see what actually fails.";
        }

        await storage.WriteBytesAsync(resolved, Utf8.GetBytes(content), cancellationToken);
        return $"Wrote {content.Length} characters to {storage.Show(path, resolved)}{storage.Place}";
    }

    /// <summary>
    /// Lists a folder's entries, folders first, each folder marked with a trailing slash. An empty folder gets a one-line note
    /// instead of an empty reply.
    /// </summary>
    public string ListDirectory(string path)
    {
        string resolved = storage.Resolve(path);
        storage.Audit("list_directory");
        using IDisposable held = storage.Enter();
        if (!storage.DirectoryExists(resolved))
        {
            return $"Error: directory not found{storage.Place}: {storage.Show(path, resolved)}";
        }

        if (storage.List(resolved) is not { } entries)
        {
            return $"Error: directory cannot be read{storage.Place}: {storage.Show(path, resolved)}";
        }

        string[] names =
        [
            .. entries.Where(entry => entry.IsDirectory).Select(entry => entry.Name + "/").Order(StringComparer.OrdinalIgnoreCase),
            .. entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Name).Order(StringComparer.OrdinalIgnoreCase),
        ];
        return names.Length == 0 ? "(empty directory)" : string.Join("\n", names);
    }

    // A model that rewrites a whole file writes plain line feeds and often leaves out the last one. The file keeps its own form,
    // so that only the lines that really changed show as changes.
    private static string WithLineBreaksOf(string? existing, string content)
    {
        if (string.IsNullOrEmpty(existing) || content.Length == 0) return content;
        if (existing.EndsWith('\n') && !content.EndsWith('\n')) content += "\n";
        bool windowsBreaks = existing.Contains("\r\n", StringComparison.Ordinal) && !content.Contains('\r', StringComparison.Ordinal);
        return windowsBreaks ? content.Replace("\n", "\r\n", StringComparison.Ordinal) : content;
    }

    // The text of a file, honouring a byte order mark.
    private async Task<string> ReadTextAsync(string resolved, CancellationToken cancellationToken) =>
        (await DecodeAsync(await storage.ReadBytesAsync(resolved, cancellationToken) ?? [], cancellationToken)).Content;
}
