namespace AgentFleet;

/// <summary>
/// What a passing check means for the round. The model ends the round itself, because the check may pass before the work is done: one round
/// ended with a panel that was drawn and that nothing opened. While a file the step lists is still as it was, the reply names it.
/// </summary>
internal sealed partial class EditCheckGate
{
    // The unchanged listed files by the key the edits are tracked under, each with the path the model is shown
    // and the bytes it had when the watch began.
    private readonly Dictionary<string, ListedFile> _listedByKey = new(StringComparer.Ordinal);

    // The most passing edits in a row once every listed file is changed: enough to finish the work, too few to polish it without end.
    private const int MostPassingEdits = 8;

    // The fewest listed files any passing check has left unchanged. Only a lower count is progress, so a file that is changed and
    // put back again and again cannot keep a round going.
    private int _fewestUnchanged = int.MaxValue;

    // A path that cannot be resolved cannot be watched, so the round does not wait for it. The acceptance rules still see the file.
    private async Task WatchListedFilesAsync(CancellationToken cancellationToken)
    {
        foreach (string file in UnchangedListedFiles)
        {
            try
            {
                _listedByKey[_files.Canonical(file)] = new ListedFile(file, await _files.ReadBytesAsync(file, cancellationToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _log($"listed file {file}: not waited for: {exception.Message}");
            }
        }
    }

    private async Task<List<string>> ListedFilesStillUnchangedAsync(CancellationToken cancellationToken)
    {
        string[] changed = [.. _touched.Where(pair => !SameBytes(pair.Value.Original, pair.Value.Current)).Select(pair => pair.Key)];
        var unchanged = new List<string>();
        foreach ((string key, ListedFile file) in _listedByKey)
        {
            bool edited = changed.Any(path => path == key || path.StartsWith(key + "/", StringComparison.Ordinal));
            if (!edited && !await ChangedByCommandAsync(file, cancellationToken))
            {
                unchanged.Add(file.Path);
            }
        }

        return unchanged;
    }

    // A command can change a listed file too, such as an install that writes the lock file.
    private async Task<bool> ChangedByCommandAsync(ListedFile file, CancellationToken cancellationToken)
    {
        try
        {
            return !SameBytes(file.Original, await _files.ReadBytesAsync(file.Path, cancellationToken));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log($"listed file {file.Path}: could not be read, taken as unchanged: {exception.Message}");
            return false;
        }
    }

    // The check passes: this state becomes the best one, and the model goes on until it says that the step is done. The run stops when the
    // edits have stopped reaching the listed files that are left for longer than the patience allows, or, with none left, after too many edits.
    private async Task<string> KeepPassingEditAsync(string path, string toolReply, RoundScore score, long milliseconds, CancellationToken cancellationToken)
    {
        List<string> unchanged = await ListedFilesStillUnchangedAsync(cancellationToken);
        _passed = true;
        _best = new BestState(score, Snapshot());
        _notImproving = unchanged.Count < _fewestUnchanged ? 0 : _notImproving + 1;
        _fewestUnchanged = Math.Min(_fewestUnchanged, unchanged.Count);
        bool stop = _notImproving > (unchanged.Count == 0 ? MostPassingEdits : _settings.Patience);
        if (stop) _stopRequested = true;

        string left = unchanged.Count == 0 ? string.Empty : $", listed files unchanged: {string.Join(", ", unchanged)}";
        _log($"edit {path}: {milliseconds} ms, loads yes, {score.Failures} failing, best {Best(score)}, {(stop ? "stop" : "go on")}: all checks pass{left}");
        string next = stop ? PassedLine : unchanged.Count == 0 ? PassedGoOnLine : UntouchedFileRules.Message(unchanged);
        return $"{toolReply}\n{next}\n{SuffixLine(score, score, BestAction)}";
    }

    private sealed record ListedFile(string Path, byte[]? Original);
}
