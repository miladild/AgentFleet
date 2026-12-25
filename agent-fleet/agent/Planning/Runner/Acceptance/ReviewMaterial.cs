using System.Text;

namespace AgentFleet;

/// <summary>A file the reviewer may be shown.</summary>
/// <param name="Path">The path relative to the project folder.</param>
/// <param name="Content">The whole text as it is now.</param>
/// <param name="Before">The text when the step started; null for a new file and for one whose starting text is not known.</param>
internal sealed record ReviewFile(string Path, string Content, string? Before = null);

/// <summary>
/// The part of a step's files that fits in one reviewer's context window. A prompt that is too long is cut in the middle, and the reviewer
/// then judges code it never saw. So a file that does not fit whole is shown by its changed lines, which is what the step did, and a file
/// that does not fit at all is named, so that the reviewer reads it or says that it did not see it.
/// </summary>
/// <param name="Shown">The files shown, each with its whole text or the changed parts of it.</param>
/// <param name="LeftOut">The paths of the files that did not fit.</param>
internal sealed record ReviewMaterial(IReadOnlyList<(string Path, string Text)> Shown, IReadOnlyList<string> LeftOut)
{
    // The unchanged lines kept on both sides of a change, so that the reviewer sees which function it is in.
    private const int LinesAround = 12;

    /// <summary>Chooses what to show: every file's changes first, in the order given, then whole files where there is room left.</summary>
    /// <param name="files">The files, the most important first.</param>
    /// <param name="budget">The most characters of all the files together.</param>
    internal static ReviewMaterial Fit(IReadOnlyList<ReviewFile> files, int budget)
    {
        var shown = new List<(ReviewFile File, string Text)>();
        var leftOut = new List<string>();
        int room = budget;
        foreach (ReviewFile file in files)
        {
            string changes = Changes(file);
            if (changes.Length > room)
            {
                leftOut.Add(file.Path);
                continue;
            }

            room -= changes.Length;
            shown.Add((file, changes));
        }

        for (int index = 0; index < shown.Count; index++)
        {
            (ReviewFile file, string text) = shown[index];
            int more = file.Content.Length - text.Length;
            if (text != file.Content && file.Content.Length <= StepReview.MaxCharactersPerFile && more <= room)
            {
                room -= more;
                shown[index] = (file, file.Content);
            }
        }

        return new ReviewMaterial([.. shown.Select(entry => (entry.File.Path, entry.Text))], leftOut);
    }

    // The shortest text that still shows what the step did to the file.
    private static string Changes(ReviewFile file)
    {
        if (file.Before is null)
        {
            return file.Content.Length > StepReview.MaxCharactersPerFile
                ? file.Content[..StepReview.MaxCharactersPerFile] + "\n[the rest of the file is cut; read it with read_file]"
                : file.Content;
        }

        LineChange change = LineDiff.Compute(file.Before, file.Content);
        if (change is { TooLarge: false, Added.Count: 0, Removed.Count: 0 })
        {
            return "[the step did not change this file; read it with read_file when you need it]";
        }

        string parts = change.TooLarge ? file.Content : ChangedParts(file.Content, change);
        string text = parts.Length < file.Content.Length ? parts : file.Content;
        return text.Length > StepReview.MaxCharactersPerFile
            ? text[..StepReview.MaxCharactersPerFile] + "\n[the rest is cut; read the file with read_file]"
            : text;
    }

    private static string ChangedParts(string content, LineChange change)
    {
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var keep = new bool[lines.Length];
        foreach (int at in change.AddedAt)
        {
            for (int line = Math.Max(0, at - LinesAround); line <= Math.Min(lines.Length - 1, at + LinesAround); line++) keep[line] = true;
        }

        var text = new StringBuilder();
        for (int line = 0; line < lines.Length; line++)
        {
            if (keep[line])
            {
                text.Append(lines[line]).Append('\n');
                continue;
            }

            int first = line;
            while (line + 1 < lines.Length && !keep[line + 1]) line++;
            text.Append($"[lines {first + 1} to {line + 1}: the step added nothing here]\n");
        }

        if (change.Removed.Count > 0)
        {
            text.Append($"[lines the step removed: {string.Join(" / ", change.Removed.Select(line => line.Trim()).Where(line => line.Length > 0).Take(LinesAround))}]\n");
        }

        return text.ToString();
    }
}
