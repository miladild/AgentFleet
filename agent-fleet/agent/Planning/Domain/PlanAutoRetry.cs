namespace AgentFleet;

/// <summary>
/// How many times the runner gives a parked step a fresh repair ladder by itself before it is left for the user. A plan left
/// to run unattended is not stopped by a step that a second pass, from the best state the first one left, can finish.
/// </summary>
internal static class PlanAutoRetry
{
    /// <summary>The automatic retries a plan gets when it does not say.</summary>
    public const int Default = 2;
    /// <summary>The most automatic retries a plan or a step may ask for.</summary>
    public const int Max = 5;

    /// <summary>
    /// The most automatic retries a step may be granted beyond its normal budget because every pass left fewer failing checks than
    /// the one before. A step that is still getting better is worth another pass; one that is not is parked as before.
    /// </summary>
    public const int MaxProgressRetries = 2;

    /// <summary>The automatic retries the plan allows, kept within 0 to Max.</summary>
    public static int For(PlanRecord plan) => Math.Clamp(plan.AutoRetries ?? Default, 0, Max);

    /// <summary>A step's own number, when it has one, wins over the plan's.</summary>
    public static int For(PlanRecord plan, PlanStep step) => Math.Clamp(step.AutoRetries ?? plan.AutoRetries ?? Default, 0, Max);
}
