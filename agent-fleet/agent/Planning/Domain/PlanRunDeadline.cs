namespace AgentFleet;

/// <summary>How long an approved plan may run before its run deadline passes.</summary>
internal static class PlanRunDeadline
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromHours(8);
}
