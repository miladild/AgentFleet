namespace AgentFleet;

/// <summary>
/// How many times the runner gives a parked step a fresh repair ladder by itself before it is left for the user. A plan left
/// to run unattended is not stopped by a step that a second pass, from the best state the first one left, can finish.
/// </summary>
internal static class PlanAutoRetry
{
    public const int Default = 2;
    public const int Max = 5;

    public static int For(PlanRecord plan) => Math.Clamp(plan.AutoRetries ?? Default, 0, Max);

    /// <summary>A step's own number, when it has one, wins over the plan's.</summary>
    public static int For(PlanRecord plan, PlanStep step) => Math.Clamp(step.AutoRetries ?? plan.AutoRetries ?? Default, 0, Max);
}
