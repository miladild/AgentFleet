namespace AgentFleet;

/// <summary>
/// The gate of a step whose check names no failing test before the first edit, as when the step writes the test file its check runs.
/// There is nothing to measure an edit against then: more failures may only mean more tests, and a first pass may come from the first
/// of many. So the model hears the result after each edit, and the gate undoes nothing, puts nothing back and ends no round.
/// </summary>
internal sealed partial class EditCheckGate
{
    private bool _feedbackOnly;

    private async Task<string> TellResultAsync(string path, string toolReply, string output, long milliseconds, CancellationToken cancellationToken)
    {
        if (output.StartsWith("Exit code: 0", StringComparison.Ordinal))
        {
            List<string> unchanged = await ListedFilesStillUnchangedAsync(cancellationToken);
            _log($"edit {path}: {milliseconds} ms, the check passes, feedback only");
            return $"{toolReply}\n{(unchanged.Count > 0 ? UntouchedFileRules.Message(unchanged) : FeedbackPassedLine)}";
        }

        string result = Score(output) is { } score ? Now(score) : "it fails and names no failing test";
        _log($"edit {path}: {milliseconds} ms, {result}, feedback only");
        return $"{toolReply}\n[The step's check after this edit: {result}.]\n{ProblemLines(output)}";
    }
}
