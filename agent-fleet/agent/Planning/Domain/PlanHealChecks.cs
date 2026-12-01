namespace AgentFleet;

/// <summary>
/// What the runner does when a step's check is broken (it never finishes, does not parse in the worker's shell, names a
/// program that is not there) rather than failing on its merits: fix it by itself, or park the step with the proposal.
/// </summary>
internal static class PlanHealChecks
{
    public const string Auto = "auto";
    public const string Ask = "ask";

    // A plan saved before the setting existed heals by itself, like a new one: nobody is there to ask at night.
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
