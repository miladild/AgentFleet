namespace AgentFleet;

/// <summary>How long an approved plan may run before its run deadline passes.</summary>
internal static class PlanRunDeadline
{
    /// <summary>The run time an approved plan gets when no other is set: eight hours.</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromHours(8);
}
