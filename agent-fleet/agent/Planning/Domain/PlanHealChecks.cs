namespace AgentFleet;

/// <summary>
/// What the runner does when a step's check is broken (it never finishes, does not parse in the worker's shell, names a
/// program that is not there) rather than failing on its merits: fix it by itself, or park the step with the proposal.
/// </summary>
internal static class PlanHealChecks
{
    /// <summary>The mode in which the runner fixes a broken check by itself.</summary>
    public const string Auto = "auto";
    /// <summary>The mode in which a broken check is parked with its proposal and the user decides.</summary>
    public const string Ask = "ask";

    /// <summary>
    /// Whether the runner heals broken checks by itself. A plan saved before the setting existed heals by itself,
    /// like a new one: nobody is there to ask at night.
    /// </summary>
    public static bool IsAuto(string? mode) => !string.Equals(mode, Ask, StringComparison.OrdinalIgnoreCase);

    /// <summary>The mode as it is written in a plan (any case, surrounding spaces allowed), or null when it is not one of the modes.</summary>
    internal static string? Normalize(string? mode) =>
        mode?.Trim().ToLowerInvariant() switch
        {
            Auto => Auto,
            Ask => Ask,
            _ => null
        };
}
