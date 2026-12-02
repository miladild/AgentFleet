namespace AgentFleet;

/// <summary>The status words a plan moves through. They are stored with the plan and shown in the plan list.</summary>
internal static class PlanStatus
{
    /// <summary>The plan is proposed and waits for the user to approve or reject it.</summary>
    public const string AwaitingApproval = "awaiting-approval";

    /// <summary>The user approved the plan and its run has not started yet.</summary>
    public const string Approved = "approved";

    /// <summary>The plan's steps are being run.</summary>
    public const string Running = "running";

    /// <summary>A run stopped on a problem the user has to look at; approving the plan again runs its stopped steps.</summary>
    public const string Blocked = "blocked";

    /// <summary>Every step of the plan is done.</summary>
    public const string Done = "done";

    /// <summary>The user rejected the plan, or a newer proposal in the same chat replaced it.</summary>
    public const string Rejected = "rejected";

    /// <summary>A done or rejected plan does not change status again: no later write moves it.</summary>
    public static bool IsFinal(string status) => status is Done or Rejected;
}

/// <summary>The status words a single step of a plan moves through.</summary>
internal static class StepStatus
{
    /// <summary>The step has not started, or has been reset to start again from scratch.</summary>
    public const string Pending = "pending";

    /// <summary>A worker is working on the step now.</summary>
    public const string Running = "running";

    /// <summary>The step is finished.</summary>
    public const string Done = "done";

    /// <summary>The last attempt at the step failed and a person needs to look at the project before it goes on.</summary>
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
