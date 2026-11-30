namespace AgentFleet;

// A step's test rulings: when one is asked for and how long its note stays.
/// <summary>What a step keeps about test rulings between its rounds.</summary>
internal sealed class StepRulings(CarriedRuling? carried)
{
    // A ruling is given once per step, so its note leads every later failure of the step, not only the next one: measured, a
    // ruler named the exact fix, the next answer made no tool call, and the seven rounds after it never saw the ruling again.
    // A code-wrong ruling from before the runner's own retry of this step is kept (see CarriedRulingOf), for as long as the check
    // fails with the error it was made for (see RulingFailure).
    public string? Note { get; set; } = carried?.Note;

    public string? FailureLine { get; set; } = carried?.FailureLine;

    // Rounds in a row whose check failed only on tests the step wrote itself (see RuleOnOwnTestAsync).
    public int OwnTestRounds { get; set; }

    /// <summary>The failure with the ruling in front of it.</summary>
    public string Lead(string? failure) => $"{Note}\n\n{failure}";
}
