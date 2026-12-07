namespace AgentFleet;

/// <summary>
/// The rungs of the repair ladder by number, their names and what counts as a failed round. They live below the ladder so the
/// run report can use them without reaching into the runner's repair code.
/// </summary>
internal static class RepairRungs
{
    /// <summary>Rung 1: the model tier the step was asked for.</summary>
    public const int RequestedTier = 1;

    /// <summary>Rung 2: the hub model, continuing the same conversation.</summary>
    public const int Hub = 2;

    /// <summary>Rung 3: a fresh conversation, started from a brief of what was tried.</summary>
    public const int Fresh = 3;

    /// <summary>The name of a rung as the messages to the model say it.</summary>
    public static string Name(int rung) => rung switch
    {
        RequestedTier => "the requested tier",
        Hub => "the hub model, same conversation",
        _ => "a fresh conversation with a brief"
    };

    /// <summary>A round whose check ran and failed (a model call that never got that far has no round number).</summary>
    public static bool IsVerdictRound(PlanRunEvent runEvent) =>
        runEvent.Kind == RunEventKind.RoundClassified && runEvent.Round is not null &&
        !string.Equals(runEvent.FailureClass, "Passed", StringComparison.Ordinal);
}
