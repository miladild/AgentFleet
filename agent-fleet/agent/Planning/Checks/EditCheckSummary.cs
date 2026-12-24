namespace AgentFleet;

/// <summary>What one attempt's edit check did: its counts, whether the last edit was put back, the best state, whether it stopped, and whether it was switched off.</summary>
internal sealed record EditCheckSummary(
    EditCheckCounts Counts,
    bool FinalRestored,
    RoundScore? Best,
    bool Stopped,
    EditCheckSwitch Switch)
{
    /// <summary>One line for the run log: the counts, the best state, and whether the check was switched off.</summary>
    public string Describe()
    {
        string best = Best is { } score ? EditCheckGate.Now(score) : Switch.Disabled || Counts.Checks == 0 ? "no baseline" : "no baseline (feedback only)";
        string state = Switch.Disabled ? $"switched off ({Switch.DisabledReason})" : "not switched off";
        string writes = Counts.FailedWrites > 0 ? $", {Counts.FailedWrites} write{(Counts.FailedWrites == 1 ? string.Empty : "s")} failed" : string.Empty;
        return $"{Counts.Checks} checks, {Counts.Refused} refused, {Counts.Restored} restored, best {best}, {state}{writes}.";
    }
}
