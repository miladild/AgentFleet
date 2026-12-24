using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>What the repeated-run watch asks for after a command: nothing, a note, or an end to the round.</summary>
internal enum RepeatedRunAction
{
    /// <summary>The command is not a repeat that needs a word yet.</summary>
    None,
    /// <summary>The same command has now run several times with nothing changed: the result carries a note.</summary>
    Note,
    /// <summary>The same command has run too many times with nothing changed: the round ends.</summary>
    Stop
}

/// <summary>The watch's answer to one command: what to do, how many identical runs in a row there are, and what to tell the model.</summary>
internal readonly record struct RepeatedRunDecision(RepeatedRunAction Action, int Repeats, string? Note);

/// <summary>
/// Counts, for one round of a step attempt, how many times in a row the worker ran the identical command with no successful
/// file change in between. Running the same command again cannot give a different answer when nothing changed, so the third run
/// gets a note and the fifth ends the round. A successful edit, a different command, or any other change of the files starts the
/// count again; calls that only look (reads, searches) neither count nor reset it. The text is compared with its whitespace
/// normalised. Runs that differ only in the filter their output goes through count together for the note, but never end the round:
/// a filter may have hidden the answer. It takes a lock, because the invoker may call it from the model's tool loop and the round loop.
/// </summary>
internal sealed partial class RepeatedRunWatch
{
    /// <summary>The identical run that gets a note.</summary>
    public const int NoteAt = 3;

    /// <summary>The identical run that ends the round.</summary>
    public const int StopAt = 5;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    // The filter at the end of a command: "2>&1 | tail -50", "| Select-String -Pattern x | Select-Object -First 5". When anything
    // but filters follows, nothing is cut: "| grep a | xargs node --test" is other work each time.
    [GeneratedRegex(@"(?: 2>&1)?(?: ?\| ?(?:tail|head|grep|findstr|Select-String|Select-Object|Out-String)\b(?:""[^""]*""|'[^']*'|[^;&|""'])*)*$", RegexOptions.IgnoreCase)]
    private static partial Regex OutputFilter();

    private readonly object _gate = new();
    private string? _command;
    private int _repeats;
    private string? _unfiltered;
    private int _unfilteredRuns;

    /// <summary>Counts one finished tool call and says what to do about it.</summary>
    /// <param name="toolName">The tool the model called.</param>
    /// <param name="command">For a run_command call, the command text; ignored for other tools.</param>
    /// <param name="succeeded">Whether the call worked; only a successful edit starts the count again.</param>
    public RepeatedRunDecision Observe(string toolName, string? command, bool succeeded)
    {
        lock (_gate)
        {
            if (StepToolActivity.IsEdit(toolName))
            {
                if (succeeded)
                {
                    Clear();
                }

                return new RepeatedRunDecision(RepeatedRunAction.None, 0, null);
            }

            if (toolName != "run_command" || string.IsNullOrWhiteSpace(command))
            {
                // A read, a search or a git look: the files are as they were, so the count stands.
                return new RepeatedRunDecision(RepeatedRunAction.None, _repeats, null);
            }

            string normalised = Whitespace().Replace(command.Trim(), " ");
            _repeats = string.Equals(normalised, _command, StringComparison.Ordinal) ? _repeats + 1 : 1;
            _command = normalised;
            // A line break separates commands too, and the normalised text no longer shows it.
            string unfiltered = command.Trim().Contains('\n') ? normalised : OutputFilter().Replace(normalised, string.Empty, 1);
            _unfilteredRuns = string.Equals(unfiltered, _unfiltered, StringComparison.Ordinal) ? _unfilteredRuns + 1 : 1;
            _unfiltered = unfiltered;
            if (_repeats >= StopAt)
            {
                return new RepeatedRunDecision(RepeatedRunAction.Stop, _repeats,
                    $"This exact command has now run {_repeats} times in a row with no file changed in between, and gave the same result each time. " +
                    "It was not run again to find out more. This round ends here.");
            }

            if (_repeats >= NoteAt)
            {
                return new RepeatedRunDecision(RepeatedRunAction.Note, _repeats,
                    $"This exact command has now run {_repeats} times in a row with no file changed in between, and gave the same result each time. " +
                    "Running it again cannot change that: change a file, or try something else.");
            }

            return _unfilteredRuns >= NoteAt
                ? new RepeatedRunDecision(RepeatedRunAction.Note, _unfilteredRuns,
                    $"`{unfiltered}` has now run {_unfilteredRuns} times in a row with no file changed in between; only the filter on its output differed. " +
                    "Its result cannot change. If a filter hid what you need, run it once without one; otherwise go on.")
                : new RepeatedRunDecision(RepeatedRunAction.None, _repeats, null);
        }
    }

    /// <summary>Starts the count again, as a change to the files does.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            Clear();
        }
    }

    private void Clear()
    {
        _command = null;
        _repeats = 0;
        _unfiltered = null;
        _unfilteredRuns = 0;
    }
}
