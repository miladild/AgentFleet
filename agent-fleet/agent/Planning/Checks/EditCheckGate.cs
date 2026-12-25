using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Runs the step's approved check after each file write or edit a worker model makes, so a model hears at once when an
/// edit stops a loading project from loading, and a run that stops improving goes back to its best state. Scoring is the
/// runner's own (<c>scoreOf</c>), so this gate and the runner agree on what better means. One gate serves one attempt.
/// </summary>
internal sealed partial class EditCheckGate : IEditCheck
{
    private const string PassedLine = "All checks pass. The fleet runs the final check now.";
    private const string PassedGoOnLine =
        "All checks pass. They do not test everything: compare the step's text with your code once more. If a part is missing, go on; when the step is done, end with a short summary.";
    private const string FeedbackPassedLine = "[The step's check passes after this edit. When the step is done, end with a short summary; otherwise go on.]";
    private const string BestAction = "This is the best state so far.";
    private const string NotBetterAction = "It did not improve on the best state.";
    private const string UndoneAction = "The edit was undone.";
    private const string RestoredAction = "The files were put back to the best state.";
    private static readonly Regex ProblemLine = new("error|✖|✗|×|fail|unexpected|expected|exception", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExpectedLine = new(@"\bexpected\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly IEditCheckFiles _files;
    private readonly Func<CancellationToken, Task<string>> _runCheck;
    private readonly Func<string, RoundScore?> _scoreOf;
    private readonly EditCheckSettings _settings;
    private readonly Action<string> _log;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, Touched> _touched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _refusals = new(StringComparer.Ordinal);
    private PendingEdit? _pending;
    private BestState? _best;
    private bool _baselineLoads;
    private bool _baselineTaken;
    private RoundScore? _lastScore;
    private bool _lastChecked;
    private bool _passed;
    private int _checks;
    private int _refused;
    private int _restores;
    private int _notImproving;
    private int _failedWrites;
    private bool _stopRequested;
    private bool _disabled;
    private string? _disabledReason;

    /// <summary>
    /// Creates the gate for one attempt. A settings value that switches it off makes every call do nothing. The clock times
    /// each check and its time limit; it is the system clock unless one is given.
    /// </summary>
    public EditCheckGate(IEditCheckFiles files, Func<CancellationToken, Task<string>> runCheck, Func<string, RoundScore?> scoreOf,
        EditCheckSettings settings, Action<string> log, TimeProvider? time = null)
    {
        _files = files;
        _runCheck = runCheck;
        _scoreOf = scoreOf;
        _settings = settings;
        _log = log;
        _time = time ?? TimeProvider.System;
        if (!settings.Enabled) Disable("switched off in the settings");
    }

    /// <summary>
    /// The files the step lists that it had not changed when the attempt began, as project-relative paths. A passing check does
    /// not end the round while one of them is still unchanged. Empty when the step waits for no listed file.
    /// </summary>
    public IReadOnlyList<string> UnchangedListedFiles { private get; init; } = [];

    private TestRunNames? _testsBefore;

    /// <summary>The tests the check named before the step's changes: the ones given, or those of this gate's own baseline check.</summary>
    public TestRunNames? TestsBefore { get => _testsBefore; init => _testsBefore = value; }

    /// <summary>True once the model's round should end: every check passes and no listed file is left unchanged, or the run stalled.</summary>
    public bool StopRequested => _stopRequested;

    /// <summary>Gives up the check for the rest of the attempt. The files are left as they are.</summary>
    public void Disable(string reason)
    {
        if (_disabled) return;
        _disabled = true;
        _disabledReason = reason;
        _lastChecked = false;
        _pending = null;
        _log($"edit check switched off: {reason}");
    }

    /// <summary>Called before a write or edit. The first call runs the baseline check.</summary>
    public async Task BeforeMutationAsync(string path, CancellationToken cancellationToken)
    {
        if (_disabled) return;
        _pending = null;
        if (!_baselineTaken)
        {
            _baselineTaken = true;
            await TakeBaselineAsync(cancellationToken);
            if (_disabled) return;
            await WatchListedFilesAsync(cancellationToken);
        }

        try
        {
            byte[]? previous = await _files.ReadBytesAsync(path, cancellationToken);
            _pending = new PendingEdit(_files.Canonical(path), path, previous);
        }
        catch (WorkerPathRefusedException exception)
        {
            // The file tools refuse this path themselves (a frozen test file, a file the project does not sync), so no edit
            // happens here to check. The gate stays on for the other edits.
            _log($"edit {path}: not tracked, the tools refuse this path: {exception.Message}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Disable($"could not read a file before an edit: {exception.Message}");
        }
    }

    /// <summary>
    /// Called after a write or edit that the tool reported as done. Returns the text the model sees: the tool's reply, or
    /// the refusal, plus one line with the result of the check.
    /// </summary>
    public async Task<string> AfterMutationAsync(string path, string toolReply, CancellationToken cancellationToken)
    {
        PendingEdit? pending = _pending;
        _pending = null;
        if (_disabled || pending is null || (_best is null && !_feedbackOnly)) return toolReply;

        (bool read, byte[]? current) = await ReadEditedFileAsync(path, cancellationToken);
        if (!read) return toolReply;

        Touched touched = TrackEdit(path, pending, current);
        (RoundScore? scoreBeforeEdit, bool checkedBeforeEdit) = TakeLastCheckState();
        long started = _time.GetTimestamp();
        string? output = await RunCheckAsync(cancellationToken);
        long milliseconds = (long)_time.GetElapsedTime(started).TotalMilliseconds;
        if (output is null) return toolReply;

        _checks++;
        if (!output.StartsWith("Exit code:", StringComparison.Ordinal))
        {
            Disable("the check did not run: its output does not start with the exit code");
            return toolReply;
        }

        if (_feedbackOnly || _best is null)
        {
            return await TellResultAsync(path, toolReply, output, milliseconds, cancellationToken);
        }

        if (Score(output) is not { } score)
        {
            _log($"edit {path}: {milliseconds} ms, no failing test named, kept, not counted");
            return $"{toolReply}\n{Suffix($"no failing test named", _best.Score, "The edit is kept and not counted.")}";
        }

        _lastScore = score;
        _lastChecked = true;
        if (output.StartsWith("Exit code: 0", StringComparison.Ordinal))
        {
            return await KeepPassingEditAsync(path, toolReply, score, milliseconds, cancellationToken);
        }

        var edit = new CheckedEdit(path, pending, touched, new EditCheckRun(output, milliseconds), new LastCheckState(scoreBeforeEdit, checkedBeforeEdit));
        if (BrokenTests(output) is { Count: > 0 } broken) toolReply = $"{toolReply}\n{RepairMessages.BrokenTestsNote(broken)}";
        return await JudgeFailingEditAsync(edit, toolReply, score, cancellationToken);
    }

    // The check does not pass after this edit: the edit is undone when the project stops loading too often, otherwise it is kept
    // and compared with the best state.
    private async Task<string> JudgeFailingEditAsync(CheckedEdit edit, string toolReply, RoundScore score, CancellationToken cancellationToken)
    {
        string? warning = null;
        if (_baselineLoads && !score.Compiles)
        {
            int refusals = _refusals.GetValueOrDefault(edit.Pending.Key);
            if (refusals < _settings.RefusalsBeforeKeeping)
            {
                _refusals[edit.Pending.Key] = refusals + 1;
                _refused++;
                return await UndoAsync(edit, score, cancellationToken);
            }

            warning = $"Warning: the project no longer loads after this edit to {edit.Path}. The edit is kept, so fix the cause in your next edit:\n{ProblemLines(edit.Run.Output)}";
        }

        if (_best!.Score.IsWorseThan(score))
        {
            _best = new BestState(score, Snapshot());
            _notImproving = 0;
            _log($"edit {edit.Path}: {edit.Run.Milliseconds} ms, loads {Yes(score)}, {score.Failures} failing, best {Best(score)}, kept as the best state");
            return $"{warning ?? toolReply}\n{SuffixLine(score, score, BestAction)}";
        }

        _notImproving++;
        if (_notImproving > _settings.Patience)
        {
            return await RestoreAsync(edit, toolReply, score, cancellationToken);
        }

        _log($"edit {edit.Path}: {edit.Run.Milliseconds} ms, loads {Yes(score)}, {score.Failures} failing, best {Best(_best.Score)}, kept, not an improvement");
        return $"{warning ?? toolReply}\n{SuffixLine(score, _best.Score, NotBetterAction)}";
    }

    // Reads the file as the edit left it. The flag is false when the file is not tracked or the gate was switched off.
    private async Task<(bool Read, byte[]? Current)> ReadEditedFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return (true, await _files.ReadBytesAsync(path, cancellationToken));
        }
        catch (WorkerPathRefusedException exception)
        {
            _log($"edit {path}: not tracked, the tools refuse this path: {exception.Message}");
            return (false, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Disable($"could not read {path} after an edit: {exception.Message}");
            return (false, null);
        }
    }

    private Touched TrackEdit(string path, PendingEdit pending, byte[]? current)
    {
        if (!_touched.TryGetValue(pending.Key, out Touched? touched))
        {
            touched = new Touched(path, pending.Previous);
            _touched[pending.Key] = touched;
        }

        touched.Current = current;
        return touched;
    }

    // The state before this edit: an undone edit puts it back, so FinishAsync judges the files as they now are.
    private (RoundScore? Score, bool Checked) TakeLastCheckState()
    {
        var state = (_lastScore, _lastChecked);
        _lastChecked = false;
        return state;
    }

    /// <summary>
    /// Called once the attempt's model is done. If the last checked state is worse than the best one, the best one is put back,
    /// so the final check and the sync to the hub see it. The same goes for a last state whose failure could not be scored after
    /// the check had passed. Never throws.
    /// </summary>
    public async Task<EditCheckSummary> FinishAsync(CancellationToken cancellationToken)
    {
        _pending = null;
        bool finalRestored = false;
        bool worse = _lastChecked ? _lastScore is { } last && _best is { } state && last.IsWorseThan(state.Score) : _passed && !_disabled;
        if (worse && _best is { } best)
        {
            await WriteBestAsync(cancellationToken);
            _lastScore = best.Score;
            finalRestored = true;
            _log($"attempt end: best state ({Now(best.Score)}) put back");
        }

        return new EditCheckSummary(new EditCheckCounts(_checks, _refused, _restores, _failedWrites), finalRestored, _best?.Score, _stopRequested,
            new EditCheckSwitch(_disabled, _disabledReason));
    }

    private RoundScore? Score(string output) =>
        output.StartsWith("Exit code: 0", StringComparison.Ordinal) ? new RoundScore(true, 0) :
        _scoreOf(output) is { } score ? score with { Broken = BrokenTests(output).Count } : null;

    // The tests that fail in this output and passed before the step's changes.
    private IReadOnlyList<string> BrokenTests(string output) => TestRunNames.Read(output)?.BrokenSince(_testsBefore) ?? [];

    private sealed class Touched(string path, byte[]? original)
    {
        public string Path { get; } = path;

        public byte[]? Original { get; } = original;

        public byte[]? Current { get; set; } = original;
    }

    private sealed record PendingEdit(string Key, string Path, byte[]? Previous);

    /// <summary>One edit the check ran after, with what the check said and the state the edit replaced.</summary>
    private sealed record CheckedEdit(string Path, PendingEdit Pending, Touched Touched, EditCheckRun Run, LastCheckState Before);

    private sealed record BestState(RoundScore Score, Dictionary<string, byte[]?> Snapshot);
}
