namespace AgentFleet;

internal static class PlanRecoveryScope
{
    public const string WorkerOnly = "worker-only";
    public const string AllowHubRescue = "allow-hub-rescue";

    public static bool AllowsHubRescue(string? scope) =>
        string.Equals(scope, AllowHubRescue, StringComparison.OrdinalIgnoreCase);

    /// <summary>A step's own choice, when it has one, wins over the plan's.</summary>
    public static bool AllowsHubRescue(PlanRecord plan, PlanStep step) => AllowsHubRescue(step.Rescue ?? plan.RecoveryScope);

    /// <summary>The scope as it is written in a plan (any case, surrounding spaces allowed), or null when it is not one of the scopes.</summary>
    internal static string? Normalize(string? scope) =>
        scope?.Trim().ToLowerInvariant() switch
        {
            WorkerOnly => WorkerOnly,
            AllowHubRescue => AllowHubRescue,
            _ => null
        };
}
