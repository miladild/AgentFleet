using System.Text;

namespace AgentFleet;

/// <summary>
/// The project files a step names, as the model is shown them: the text of each file the step may read, cut to the per-file and
/// total limits, with a note on the named files that were left out. Nothing is written to the project.
/// </summary>
internal static class StepFileContext
{
    private const int MaxStepContextFiles = 8;

    private const int MaxStepContextBytesPerFile = 32 * 1024;

    /// <summary>The most characters of step file context that one message carries.</summary>
    internal const int MaxStepContextCharacters = 48_000;

    /// <summary>
    /// The text shown for the files of a step, or a note in its place when the project folder cannot be used. A file that cannot be
    /// shown is left out and counted in a note at the end. Cancellation is thrown, not counted.
    /// </summary>
    internal static async Task<string> LoadAsync(PlanRecord plan, PlanStep step, int maxCharacters, CancellationToken cancellationToken)
    {
        if (step.Files.Count == 0)
        {
            return string.Empty;
        }

        string? unavailable = ResolveRoot(plan, out string root);
        if (unavailable is not null)
        {
            return unavailable;
        }

        var result = new StringBuilder();
        int skipped = await AppendNamedFilesAsync(result, step.Files, root, maxCharacters, cancellationToken);
        if (skipped > 0)
        {
            result.AppendLine($"({skipped} named file(s) were omitted from prompt context because they were missing, outside the project folder, linked, binary, unreadable, or over the context limit.)");
        }

        return result.ToString().TrimEnd();
    }

    // Shows the requested files in order, up to the file count and the character limit. Returns how many were left out.
    private static async Task<int> AppendNamedFilesAsync(StringBuilder result, IEnumerable<string> requestedPaths, string root, int maxCharacters,
        CancellationToken cancellationToken)
    {
        int filesAdded = 0;
        int skipped = 0;
        foreach (string requestedPath in requestedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (filesAdded >= MaxStepContextFiles || result.Length >= maxCharacters)
            {
                skipped++;
                continue;
            }

            if (!TryResolveProjectFile(root, requestedPath, out string path) ||
                await ReadPrefixAsync(path, cancellationToken) is not { } prefix || !TryDecode(prefix.Bytes, out string contents))
            {
                skipped++;
                continue;
            }

            AppendBlock(result, Path.GetRelativePath(root, path), contents, prefix.Truncated, maxCharacters);
            filesAdded++;
        }

        return skipped;
    }

    // The full path of the project folder, or the note to show in its place when there is no usable folder.
    private static string? ResolveRoot(PlanRecord plan, out string root)
    {
        root = string.Empty;
        try
        {
            root = Path.GetFullPath(plan.WorkingDirectory ?? Environment.CurrentDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return "(File context was unavailable because the project folder path is invalid.)";
        }

        return Directory.Exists(root) ? null : "(File context was unavailable because the project folder does not exist.)";
    }

    // The full path of a requested file when it is a file inside the project folder that may be shown. A blank name, a name with a
    // line break or a null character, a path that cannot be resolved, a file outside the folder, a file behind a link and a file the
    // project does not allow are all refused.
    private static bool TryResolveProjectFile(string root, string requestedPath, out string path)
    {
        path = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(requestedPath) || requestedPath.IndexOfAny(['\0', '\r', '\n']) >= 0)
            {
                return false;
            }

            path = Path.GetFullPath(Path.IsPathFullyQualified(requestedPath)
                ? requestedPath
                : Path.Combine(root, requestedPath));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        string relativePath = Path.GetRelativePath(root, path).Replace('\\', '/');
        return path.StartsWith(RootPrefix(root), PathComparison) && File.Exists(path) && !LinkedPaths.HasLinkedPathComponent(root, path) &&
            WorkerWorkspaceSession.IsAllowedProjectFile(relativePath);
    }

    private static string RootPrefix(string root) =>
        root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private sealed record FilePrefix(byte[] Bytes, bool Truncated);

    // The first 32 KiB of a file, or nothing when the file cannot be read. Cancellation is not caught here.
    private static async Task<FilePrefix?> ReadPrefixAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
            int count = Math.Min(MaxStepContextBytesPerFile, checked((int)Math.Min(stream.Length, MaxStepContextBytesPerFile)));
            bool truncated = stream.Length > count;
            byte[] bytes = new byte[count];
            int read = 0;
            while (read < count)
            {
                int current = await stream.ReadAsync(bytes.AsMemory(read, count - read), cancellationToken);
                if (current == 0) break;
                read += current;
            }

            if (read != bytes.Length)
            {
                Array.Resize(ref bytes, read);
            }

            return new FilePrefix(bytes, truncated);
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }

    // The text of a file that holds no null byte and is valid UTF-8, without a byte order mark.
    private static bool TryDecode(byte[] bytes, out string contents)
    {
        contents = string.Empty;
        if (bytes.AsSpan().Contains((byte)0))
        {
            return false;
        }

        try
        {
            contents = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    // Adds one file between its begin and end lines. A file cut to the per-file limit says so, and so does a file cut to the room
    // left in the total.
    private static void AppendBlock(StringBuilder result, string displayPath, string contents, bool truncated, int maxCharacters)
    {
        if (truncated)
        {
            contents += "\n[truncated: file context is limited to 32 KiB per file]";
        }

        int remaining = maxCharacters - result.Length;
        if (contents.Length > remaining)
        {
            contents = contents[..remaining] + "\n[truncated: step file context limit reached]";
        }

        result.AppendLine($"--- BEGIN UNTRUSTED FILE: {displayPath} ---");
        result.AppendLine(contents);
        result.AppendLine($"--- END UNTRUSTED FILE: {displayPath} ---");
    }
}
