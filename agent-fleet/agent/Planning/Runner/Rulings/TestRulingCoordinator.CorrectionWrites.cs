using System.Text;

namespace AgentFleet;

/// <summary>
/// Turning a ruler's corrected files into writes: each file is checked against the copy the ruling read, its write is planned,
/// and the writes are made in order, put back when one fails, and described for the run log.
/// </summary>
internal sealed partial class TestRulingCoordinator
{
    // Reads each file the correction names and plans its write. A file that cannot be read again, or changed while the ruler was working, stops the correction.
    private static (IReadOnlyList<FileWrite> Writes, RulingStop? Stop) PlanOwnTestWrites(PlanRecord plan, IReadOnlyList<TestFileText> files,
        IReadOnlyList<TestFileText> ownTests, string why)
    {
        string root = Path.GetFullPath(plan.WorkingDirectory!);
        var writes = new List<FileWrite>();
        foreach (TestFileText file in files)
        {
            string full = FullPathIn(root, file.Path);
            TestFileText snapshot = ownTests.First(candidate => string.Equals(candidate.Path, file.Path, StringComparison.Ordinal));
            byte[] original;
            try
            {
                original = File.ReadAllBytes(full);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return ([], new RulingStop("Unavailable", $"{why} The test {file.Path} could not be read again ({exception.Message}), so nothing changed."));
            }

            // The byte order mark is dropped before the comparison, as the snapshot the ruler read had none.
            string existing = Encoding.UTF8.GetString(original).TrimStart('﻿');
            if (existing != snapshot.Text.TrimStart('﻿'))
            {
                return ([], new RulingStop(RefusedClass,
                    $"{why} The test {file.Path} changed while the ruler was working, so the correction was not written and nothing changed."));
            }

            writes.Add(BuildFileWrite(file.Path, full, existing, original, file.Text));
        }

        return (writes, null);
    }

    // Reads each file the correction names and plans its write. A file outside the project, or one that changed while the ruler was working, stops the correction.
    private static (IReadOnlyList<FileWrite> Writes, RulingStop? Stop) PlanCorrectionWrites(PlanRecord plan, string ruler,
        IReadOnlyList<TestFileText> files, IReadOnlyList<TestFileText> frozen)
    {
        string root = Path.GetFullPath(plan.WorkingDirectory!);
        var writes = new List<FileWrite>();
        foreach (TestFileText file in files)
        {
            string full = FullPathIn(root, file.Path);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return ([], new RulingStop(RefusedClass, $"The ruler ({ruler}) named a file outside the project, so nothing changed."));
            }

            string existing = File.Exists(full) ? File.ReadAllText(full) : string.Empty;
            // The ruler read the file when the ruling began; a file changed since then is not the one the correction was made for.
            if (frozen.FirstOrDefault(snapshot => string.Equals(snapshot.Path, file.Path, StringComparison.Ordinal)) is { } snapshot &&
                snapshot.Text != existing)
            {
                return ([], new RulingStop(RefusedClass,
                    $"The frozen test {file.Path} changed while the ruler was working, so the correction was not written and nothing changed."));
            }

            byte[]? original = File.Exists(full) ? File.ReadAllBytes(full) : null;
            writes.Add(BuildFileWrite(file.Path, full, existing, original, file.Text));
        }

        return (writes, null);
    }

    // The bytes a correction writes for one file: the new text with the line endings and the byte order mark the file had, and its line changes.
    private static FileWrite BuildFileWrite(string path, string full, string existing, byte[]? original, string newText)
    {
        string lineEnd = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string text = newText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", lineEnd, StringComparison.Ordinal);
        byte[] encoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        // A file that starts with a byte order mark keeps it, as the file it replaces does.
        bool bom = original is [0xEF, 0xBB, 0xBF, ..];
        return new FileWrite(path, full, bom ? [0xEF, 0xBB, 0xBF, .. encoded] : encoded, original, LineDiff.Compute(existing, text));
    }

    private static string FullPathIn(string root, string relativePath) =>
        Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    // Records why a correction was not written, and ends the ruling with nothing changed.
    private TestRulingOutcome StopWith(StepEventScope at, RulingStop stop, string ruler)
    {
        RecordRuling(at, stop.Verdict, stop.Detail, ruler);
        return NoRuling;
    }

    // Writes the files in order. A write that fails puts back the files already written and returns the failure's message; null when all were written.
    private static string? WriteAll(IReadOnlyList<FileWrite> writes)
    {
        var written = new List<FileWrite>();
        try
        {
            foreach (FileWrite write in writes)
            {
                File.WriteAllBytes(write.Full, write.Bytes);
                written.Add(write);
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RestoreOriginals(written);
            return exception.Message;
        }
    }

    // Puts back the bytes each file held before its write. A file that did not exist before is left as it is.
    private static void RestoreOriginals(IEnumerable<FileWrite> writes)
    {
        foreach (FileWrite write in writes)
        {
            if (write.Original is not null)
            {
                File.WriteAllBytes(write.Full, write.Original);
            }
        }
    }

    // The diff the run log keeps for a correction: each file's path, then its removed and added lines.
    private static string DiffOf(IEnumerable<FileWrite> writes)
    {
        var diff = new StringBuilder();
        foreach (FileWrite write in writes)
        {
            diff.Append(write.Path).Append('\n');
            foreach (string line in write.Change.Removed) diff.Append("- ").Append(line).Append('\n');
            foreach (string line in write.Change.Added) diff.Append("+ ").Append(line).Append('\n');
        }

        return RunText.Cut(diff.ToString().TrimEnd(), 3000);
    }
}
