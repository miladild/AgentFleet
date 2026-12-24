namespace AgentFleet;

/// <summary>
/// Keeps a round going after a passing check while a file the step lists is still as it was: the step would only be sent back
/// for that file, in a round of its own.
/// </summary>
internal sealed partial class EditCheckGate
{
    // The unchanged listed files by the key the edits are tracked under, each with the path the model is shown.
    private readonly Dictionary<string, string> _listedByKey = new(StringComparer.Ordinal);

    // The fewest listed files any passing check has left unchanged. Only a lower count is progress, so a file that is changed and
    // put back again and again cannot keep a round going.
    private int _fewestUnchanged = int.MaxValue;

    // A path that cannot be resolved cannot be watched, so the round does not wait for it. The acceptance rules still see the file.
    private void WatchListedFiles()
    {
        foreach (string file in UnchangedListedFiles)
        {
            try
            {
                _listedByKey[_files.Canonical(file)] = file;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _log($"listed file {file}: not waited for: {exception.Message}");
            }
        }
    }

    private List<string> ListedFilesStillUnchanged()
    {
        string[] changed = [.. _touched.Where(pair => !SameBytes(pair.Value.Original, pair.Value.Current)).Select(pair => pair.Key)];
        return [.. _listedByKey
            .Where(listed => !changed.Any(key => key == listed.Key || key.StartsWith(listed.Key + "/", StringComparison.Ordinal)))
            .Select(listed => listed.Value)];
    }

    // The check passes: this state becomes the best one. The run stops when no listed file is left unchanged, or when the edits
    // have stopped reaching such files for longer than the patience allows. Otherwise the model is told which files are left.
    private string KeepPassingEdit(string path, string toolReply, RoundScore score, long milliseconds)
    {
        List<string> unchanged = ListedFilesStillUnchanged();
        _best = new BestState(score, Snapshot());
        _notImproving = unchanged.Count < _fewestUnchanged ? 0 : _notImproving + 1;
        _fewestUnchanged = Math.Min(_fewestUnchanged, unchanged.Count);
        bool stop = unchanged.Count == 0 || _notImproving > _settings.Patience;
        if (stop) _stopRequested = true;

        string left = unchanged.Count == 0 ? string.Empty : $", listed files unchanged: {string.Join(", ", unchanged)}";
        _log($"edit {path}: {milliseconds} ms, loads yes, {score.Failures} failing, best {Best(score)}, {(stop ? "stop" : "go on")}: all checks pass{left}");
        return $"{toolReply}\n{(stop ? PassedLine : UntouchedFileRules.Message(unchanged))}\n{SuffixLine(score, score, BestAction)}";
    }
}
