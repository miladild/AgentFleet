namespace AgentFleet;

/// <summary>
/// Whether a model that did not write a step's code reads it against the step's text before the step is accepted on a
/// passing check. Off by default: in measured plan runs a second reader showed no benefit and added cost; opt in with Auto.
/// </summary>
internal static class PlanSecondOpinion
{
    /// <summary>The mode in which a second reader checks each step that passes its check.</summary>
    public const string Auto = "auto";
    /// <summary>The default mode: no second reader.</summary>
    public const string Off = "off";

    /// <summary>Whether the plan turns the second opinion on.</summary>
    public static bool IsOn(PlanRecord plan) => string.Equals(plan.Review, Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>A step's own choice, when it has one, wins over the plan's.</summary>
    public static bool IsOn(PlanRecord plan, PlanStep step) => string.Equals(step.Review ?? plan.Review, Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>The mode as it is written in a plan, or null when it is not one of the modes.</summary>
    internal static string? Normalize(string? mode) =>
        mode?.Trim().ToLowerInvariant() switch
        {
            Auto => Auto,
            Off => Off,
            _ => null
        };
}
