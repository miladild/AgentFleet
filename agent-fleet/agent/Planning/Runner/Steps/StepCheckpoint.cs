namespace AgentFleet;

/// <summary>The best state the step's project has been in, as the approved check saw it, and the files as they were then.</summary>
internal sealed record StepCheckpoint(
    int Rung,
    int Round,
    RoundScore Score,
    string Signature,
    IReadOnlyList<string> Names,
    string? Output,
    PlanTools.WorkSnapshot Snapshot);
