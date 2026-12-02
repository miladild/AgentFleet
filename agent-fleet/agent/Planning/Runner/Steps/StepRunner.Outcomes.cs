namespace AgentFleet;

/// <summary>
/// The outcome name and class of a check, for the run log and the stuck-step guard. Both read the same result so that the log
/// and the guard agree on what a check did.
/// </summary>
internal sealed partial class StepRunner
{
    // The outcome class of a check's run, by name, for the check's run-log event. A check that passed without reporting an exit code counts as exit 0.
    private static string CheckOutcomeName(StepCompletion result, bool timedOut) =>
        OutcomeClassifier.Name(CheckOutcomeClass(result, timedOut, textMayTellTimeLimit: false));

    // The class of a check's result. The stuck-step guard also reads the runner's own kill message in the text as a time limit
    // (a check on the hub comes back as that text); the run log takes the class from the result alone, so its entries keep one meaning.
    private static OutcomeClass CheckOutcomeClass(StepCompletion result, bool timedOut, bool textMayTellTimeLimit)
    {
        int? exitCode = result.ExitCode;
        if (exitCode is null && result.Done)
        {
            exitCode = 0;
        }

        string output = result.Output ?? result.Message;
        return textMayTellTimeLimit
            ? OutcomeClassifier.OfRunnerResult(exitCode, timedOut, output)
            : OutcomeClassifier.Of(exitCode, timedOut, output);
    }
}
