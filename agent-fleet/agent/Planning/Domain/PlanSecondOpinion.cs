namespace AgentFleet;

/// <summary>
/// Whether a model that did not write a step's code reads it against the step's text before the step is accepted on a
/// passing check. Off by default: in measured plan runs a second reader showed no benefit and added cost; opt in with Auto.
/// </summary>
internal static class PlanSecondOpinion
{
    public const string Auto = "auto";
    public const string Off = "off";

    public static bool IsOn(PlanRecord plan) => string.Equals(plan.Review, Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>A step's own choice, when it has one, wins over the plan's.</summary>
    public static bool IsOn(PlanRecord plan, PlanStep step) => string.Equals(step.Review ?? plan.Review, Auto, StringComparison.OrdinalIgnoreCase);

    internal static string? Normalize(string? mode) =>
        mode?.Trim().ToLowerInvariant() switch
        {
            Auto => Auto,
            Off => Off,
            _ => null
        };
}
