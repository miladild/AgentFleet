namespace AgentFleet;

/// <summary>The body of a request to put a question to a job's models.</summary>
internal sealed record ModelLabAskRequest(string? Question);

/// <summary>What one model answered, and how many seconds that took, the loading of the model included.</summary>
internal sealed record ModelLabAnswer(string Model, string Text, double Seconds);

/// <summary>
/// One question put to a finished job's models, as the API answers it. An answer is null until it is there, and stays null for a
/// job without that model.
/// </summary>
internal sealed record ModelLabAsk(string Question, string Status, ModelLabAnswer? Baseline, ModelLabAnswer? Trained, string? Error);

/// <summary>The states of a question.</summary>
internal static class ModelLabAskStatus
{
    /// <summary>The models are being asked.</summary>
    public const string Running = "running";

    /// <summary>Every model of the job has answered.</summary>
    public const string Done = "done";

    /// <summary>A model could not be asked or did not answer.</summary>
    public const string Failed = "failed";
}
