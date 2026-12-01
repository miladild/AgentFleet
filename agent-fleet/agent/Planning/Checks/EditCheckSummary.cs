namespace AgentFleet;

/// <summary>What one attempt's edit check did: checks run, edits undone, restores, the best state and whether it was switched off.</summary>
internal sealed record EditCheckSummary(
    int Checks,
    int Refused,
    int Restored,
    bool FinalRestored,
    RoundScore? Best,
    bool Stopped,
    bool Disabled,
    string? DisabledReason,
    int FailedWrites)
{
    public string Describe()
    {
        string best = Best is { } score ? EditCheckGate.Now(score) : "no baseline";
        string state = Disabled ? $"switched off ({DisabledReason})" : "not switched off";
        string writes = FailedWrites > 0 ? $", {FailedWrites} write{(FailedWrites == 1 ? string.Empty : "s")} failed" : string.Empty;
        return $"{Checks} checks, {Refused} refused, {Restored} restored, best {best}, {state}{writes}.";
    }
}
