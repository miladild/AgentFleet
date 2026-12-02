using System.Text;

namespace AgentFleet;

/// <summary>
/// Undoes an edit that leaves the project broken, and restores the best saved state when recent edits have not
/// helped.
/// </summary>
internal sealed partial class EditCheckGate
{
    /// <summary>The edit that does not load is undone, and the file is exactly as it was before it.</summary>
    private async Task<string> UndoAsync(CheckedEdit edit, RoundScore score, CancellationToken cancellationToken)
    {
        string path = edit.Path;
        PendingEdit pending = edit.Pending;
        Touched touched = edit.Touched;
        try
        {
            await _files.WriteBytesAsync(path, pending.Previous, cancellationToken);
            touched.Current = pending.Previous;
            _lastScore = edit.Before.Score;
            _lastChecked = edit.Before.Checked;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _failedWrites++;
            Disable($"could not undo an edit to {path}: {exception.Message}");
            return $"Warning: the project no longer loads after this edit to {path}, and the edit could not be undone:\n{ProblemLines(edit.Run.Output)}";
        }

        _log($"edit {path}: {edit.Run.Milliseconds} ms, loads no, best {Best(_best!.Score)}, refused and undone");
        return $"Error: nothing was changed in {path}. After this edit the project no longer loads:\n{ProblemLines(edit.Run.Output)}\n" +
               $"The file is exactly as it was before this edit. Fix the cause in your next edit.\n{SuffixLine(score, _best.Score, UndoneAction)}";
    }

    /// <summary>After too many edits that did not help, the files go back to the best state and the model is told which.</summary>
    private async Task<string> RestoreAsync(CheckedEdit edit, string toolReply, RoundScore score, CancellationToken cancellationToken)
    {
        int notHelped = _notImproving;
        _notImproving = 0;
        _restores++;
        List<string> putBack = await WriteBestAsync(cancellationToken);
        _lastScore = _best!.Score;
        _lastChecked = true;
        if (_restores >= 2) _stopRequested = true;

        var text = new StringBuilder(toolReply);
        string files = putBack.Count == 0 ? "no file differed" : string.Join(", ", putBack);
        text.Append($"\nRestored: the last {notHelped} edits did not help. The files are back at the best state so far ({Now(_best.Score)}): {files}. ");
        text.Append("Read them again before you edit them.");
        if (FirstFailureDetail(edit.Run.Output) is { } detail)
        {
            text.Append($"\nThe first failing test:\n{detail}");
        }

        text.Append($"\n{SuffixLine(score, _best.Score, RestoredAction)}");
        _log(
            $"edit {edit.Path}: {edit.Run.Milliseconds} ms, loads {Yes(score)}, {score.Failures} failing, best {Best(_best.Score)}, restored {putBack.Count} file(s)" +
            (_stopRequested ? ", stop: stalled" : string.Empty));
        return text.ToString();
    }

    /// <summary>Writes the best snapshot back: every touched file whose bytes differ. A file touched after the best state goes back to its original bytes.</summary>
    private async Task<List<string>> WriteBestAsync(CancellationToken cancellationToken)
    {
        var written = new List<string>();
        Dictionary<string, byte[]?> snapshot = _best?.Snapshot ?? new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach ((string key, Touched touched) in _touched)
        {
            byte[]? target = snapshot.TryGetValue(key, out byte[]? saved) ? saved : touched.Original;
            if (SameBytes(touched.Current, target)) continue;
            try
            {
                await _files.WriteBytesAsync(touched.Path, target, cancellationToken);
                touched.Current = target;
                written.Add(touched.Path);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _failedWrites++;
                _log($"could not put {touched.Path} back: {exception.Message}");
            }
        }

        return written;
    }

    private Dictionary<string, byte[]?> Snapshot() =>
        _touched.ToDictionary(pair => pair.Key, pair => pair.Value.Current, StringComparer.Ordinal);

    private static bool SameBytes(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);
}
