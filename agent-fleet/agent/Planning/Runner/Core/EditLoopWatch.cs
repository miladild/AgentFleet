namespace AgentFleet;

/// <summary>What the edit-loop watch asks for after a call: nothing, a note, or an end to the round.</summary>
internal enum EditLoopAction
{
    /// <summary>No loop that needs a word yet.</summary>
    None,
    /// <summary>The same failing tests came back after edits: the result carries a note.</summary>
    Note,
    /// <summary>The same failing tests came back too many times after edits: the round ends.</summary>
    Stop
}

/// <summary>
/// The watch's answer to one call: what to do, how many test runs in a row failed on the same tests with an edit before each, the
/// names of those tests, and what to tell the model.
/// </summary>
internal readonly record struct EditLoopDecision(EditLoopAction Action, int Repeats, IReadOnlyList<string> Names, string? Note);

/// <summary>
/// Counts, for one round of a step attempt, how many test runs in a row failed on the very same named tests although the model
/// edited files between them. Edits that do not change which tests fail are going round in circles: the run before the limit
/// gets a note, and the run at the limit ends the round, so the next round can start a new conversation with the last failure.
/// The runs are matched by the failing test names (see PlanFailure.FailureSignature), not by the command text, because the model
/// writes its test command in many ways. A rerun with no edit in between is neither counted nor reset (the repeated-run watch
/// owns it); a pass clears the count; a different set of failing tests starts it again; infrastructure results and other errors
/// are left to the stuck-step guard. An output that names no failing test, or only compiler codes, is not counted: the same
/// compiler code can be a different mistake each time. It takes a lock, because the invoker may call it from more than one loop.
/// </summary>
internal sealed class EditLoopWatch
{
    /// <summary>How many failing names a note quotes.</summary>
    private const int NamesShown = 5;

    private readonly object _gate = new();
    private readonly int _afterRuns;
    private string? _signature;
    private IReadOnlyList<string> _names = [];
    private int _repeats;
    private bool _editedSince;

    /// <summary>Makes a watch that ends the round at the given number of runs; zero or less never acts.</summary>
    public EditLoopWatch(int afterRuns)
    {
        _afterRuns = afterRuns;
    }

    /// <summary>Counts one finished tool call and says what to do about it.</summary>
    /// <param name="toolName">The tool the model called.</param>
    /// <param name="succeeded">Whether the call worked; only a successful edit counts as one.</param>
    /// <param name="testRun">For a test command, the class of its result; null for any other call.</param>
    /// <param name="output">For a test command, its printed result.</param>
    public EditLoopDecision Observe(string toolName, bool succeeded, OutcomeClass? testRun, string? output)
    {
        if (_afterRuns <= 0)
        {
            return new EditLoopDecision(EditLoopAction.None, 0, [], null);
        }

        lock (_gate)
        {
            if (StepToolActivity.IsEdit(toolName))
            {
                _editedSince |= succeeded;
                return Quiet();
            }

            switch (testRun)
            {
                case null:
                    return Quiet();
                case OutcomeClass.Pass:
                    Clear();
                    return Quiet();
                case OutcomeClass.TestFailure or OutcomeClass.CompileError:
                    return CountFailure(output);
                default:
                    // A time limit, a crash, a rejected cleanup, an open handle or another error: the stuck-step guard's business.
                    return Quiet();
            }
        }
    }

    private EditLoopDecision CountFailure(string? output)
    {
        FailureFingerprint signature = PlanFailure.FailureSignature(output);
        string[] names = [.. signature.Items.Where(item => !PlanFailure.IsBuildErrorCode(item))];
        if (names.Length == 0)
        {
            return Quiet();
        }

        if (string.Equals(signature.Value, _signature, StringComparison.Ordinal))
        {
            if (!_editedSince)
            {
                // The same result again with nothing changed: the repeated-run watch counts those.
                return Quiet();
            }

            _repeats++;
        }
        else
        {
            _signature = signature.Value;
            _repeats = 1;
        }

        _names = names;
        _editedSince = false;
        if (_repeats >= _afterRuns)
        {
            return new EditLoopDecision(EditLoopAction.Stop, _repeats, _names,
                $"{Describe()} This round ends here; the next round starts a new conversation with the last failure.");
        }

        return _repeats == _afterRuns - 1 && _repeats >= 2
            ? new EditLoopDecision(EditLoopAction.Note, _repeats, _names,
                $"{Describe()} The edits are not changing the result: read the failure again and change the approach, not the same lines once more.")
            : new EditLoopDecision(EditLoopAction.None, _repeats, _names, null);
    }

    private string Describe() =>
        $"The same failing tests came back {_repeats} times in a row, with edits in between: " +
        $"{string.Join(", ", _names.Take(NamesShown))}{(_names.Count > NamesShown ? $", and {_names.Count - NamesShown} more" : string.Empty)}.";

    private EditLoopDecision Quiet() => new(EditLoopAction.None, _repeats, _names, null);

    private void Clear()
    {
        _signature = null;
        _names = [];
        _repeats = 0;
        _editedSince = false;
    }
}
