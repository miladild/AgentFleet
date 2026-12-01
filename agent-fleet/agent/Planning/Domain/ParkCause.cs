namespace AgentFleet;

/// <summary>
/// Why a step is parked. Its Text is the fixed word the run log keeps (the parked event's failure signature) and the notice
/// carries. A word read back from a saved file that no named cause has is kept as it is, and is never retried automatically.
/// </summary>
internal readonly record struct ParkCause
{
    // The ladder of the step was spent and its check still passes, but no test ran.
    public static readonly ParkCause NoTestsRan = new("no-tests-ran", retryable: false);

    // The step changed none of the files it names (or none of its test files), so its passing check shows nothing.
    public static readonly ParkCause NoChange = new("no-change", retryable: true);

    // A reviewer that did not write the code still found the requirements unmet.
    public static readonly ParkCause Review = new("review", retryable: true);

    // The model says a fixed test is wrong, and the fixed tests still fail.
    public static readonly ParkCause TestSuspect = new("test-suspect", retryable: true);

    // The ladder was spent and the check still fails.
    public static readonly ParkCause CheckKeptFailing = new("check-kept-failing", retryable: true);

    // The step used its working time without passing its check.
    public static readonly ParkCause WorkingTime = new("working-time", retryable: true);

    // The worker cannot run or verify the step. Trying again does not change the environment.
    public static readonly ParkCause EnvironmentIssue = new("environment", retryable: false);

    // A failure nobody classified. Trying again is not expected to help.
    public static readonly ParkCause UnknownFailure = new("unknown-failure", retryable: false);

    // A check that is broken beyond what the check healer can repair.
    public static readonly ParkCause Check = new("check", retryable: false);

    private static readonly ParkCause[] Named =
    [
        NoTestsRan, NoChange, Review, TestSuspect, CheckKeptFailing, WorkingTime, EnvironmentIssue, UnknownFailure, Check,
    ];

    private ParkCause(string text, bool retryable)
    {
        Text = text;
        Retryable = retryable;
    }

    /// <summary>The word written to the run log and the saved plan.</summary>
    public string Text { get; }

    /// <summary>
    /// Whether a step parked for this cause may be retried automatically. The causes a pass from the best state may fix are
    /// those: the ladder was spent, nothing changed, the step ran out of time. An environment, a broken check or an unknown
    /// failure is not made better by trying again.
    /// </summary>
    public bool Retryable { get; }

    /// <summary>The cause a saved word names, or an unnamed cause that keeps the word and is not retried.</summary>
    public static ParkCause From(string text)
    {
        foreach (ParkCause cause in Named)
        {
            if (cause.Text == text)
            {
                return cause;
            }
        }

        return new ParkCause(text, retryable: false);
    }

    public override string ToString() => Text;
}
