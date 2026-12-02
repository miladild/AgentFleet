namespace AgentFleet;

/// <summary>
/// How far the runner may go to recover a step after a restart: on the worker only, or also through a rescue on the
/// hub.
/// </summary>
internal static class PlanRecoveryScope
{
    /// <summary>Recovery stays on the worker that ran the step.</summary>
    public const string WorkerOnly = "worker-only";
    /// <summary>Recovery may also be attempted by the hub.</summary>
    public const string AllowHubRescue = "allow-hub-rescue";

    /// <summary>Whether a scope word allows the hub to rescue a step.</summary>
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
