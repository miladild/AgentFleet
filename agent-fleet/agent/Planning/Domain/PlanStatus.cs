namespace AgentFleet;

internal static class PlanStatus
{
    public const string AwaitingApproval = "awaiting-approval";
    public const string Approved = "approved";
    public const string Running = "running";
    public const string Blocked = "blocked";
    public const string Done = "done";
    public const string Rejected = "rejected";

    /// <summary>A done or rejected plan does not change status again: no later write moves it.</summary>
    public static bool IsFinal(string status) => status is Done or Rejected;
}

internal static class StepStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";

    /// <summary>
    /// The step is stuck (its repair ladder is spent, its check is broken beyond repair, the machine cannot run it) and the
    /// run goes on without it: only the steps that depend on it wait. Failed is the harder stop that needs a person to look
    /// at the project first (the run deadline, a backend restart in the middle of a step that is not safe to repeat).
    /// </summary>
    public const string Parked = "parked";

    /// <summary>Stuck, one way or the other: waiting for the user to retry the step or skip it.</summary>
    public static bool IsStopped(string status) => status is Failed or Parked;
}
