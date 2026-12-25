namespace AgentFleet;

/// <summary>
/// Why a step is parked. Its Text is the fixed word the run log keeps (the parked event's failure signature) and the notice
/// carries. A word read back from a saved file that no named cause has is kept as it is, and is never retried automatically.
/// </summary>
internal readonly record struct ParkCause
{
    /// <summary>The ladder of the step was spent and its check still passes, but no test ran.</summary>
    public static readonly ParkCause NoTestsRan = new("no-tests-ran", retryable: false);

    /// <summary>
    /// The step changed none of the files it names (or none of its test files), so its passing check shows nothing.
    /// </summary>
    public static readonly ParkCause NoChange = new("no-change", retryable: true);

    /// <summary>A reviewer that did not write the code still found the requirements unmet.</summary>
    public static readonly ParkCause Review = new("review", retryable: true);

    /// <summary>The model says a fixed test is wrong, and the fixed tests still fail.</summary>
    public static readonly ParkCause TestSuspect = new("test-suspect", retryable: true);

    /// <summary>The ladder was spent and the check still fails.</summary>
    public static readonly ParkCause CheckKeptFailing = new("check-kept-failing", retryable: true);

    /// <summary>The step used its working time without passing its check.</summary>
    public static readonly ParkCause WorkingTime = new("working-time", retryable: true);

    /// <summary>The worker cannot run or verify the step. Trying again does not change the environment.</summary>
    public static readonly ParkCause EnvironmentIssue = new("environment", retryable: false);

    /// <summary>A failure nobody classified. Trying again is not expected to help.</summary>
    public static readonly ParkCause UnknownFailure = new("unknown-failure", retryable: false);

    /// <summary>A check that is broken beyond what the check healer can repair.</summary>
    public static readonly ParkCause Check = new("check", retryable: false);

    /// <summary>
    /// The attempt ended before any model was called, for a reason other than a worker workspace. Trying again meets the same
    /// reason, so the step stops at once instead of spending repair rounds no model worked.
    /// </summary>
    public static readonly ParkCause NoModelCall = new("no-model-call", retryable: false);

    /// <summary>
    /// The workers used up their tries, and the hub could not take its one last try (it was not ready, or its call failed). The
    /// step does not wait for the hub.
    /// </summary>
    public static readonly ParkCause HubUnavailable = new("hub-unavailable", retryable: false);

    private static readonly ParkCause[] Named =
    [
        NoTestsRan, NoChange, Review, TestSuspect, CheckKeptFailing, WorkingTime, EnvironmentIssue, UnknownFailure, Check, NoModelCall,
        HubUnavailable,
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

    /// <summary>The cause's word, the same as Text.</summary>
    public override string ToString() => Text;
}
