namespace AgentFleet;

/// <summary>What running the check of one round gave. Step and Plan are new when the check itself was repaired.</summary>
internal sealed record CheckedRound(StepCompletion Result, StepCompletion? CheckResult, string? Note, string? ParkReason,
    FailFirstResult? FailFirst, StepAcceptance.FinalCheckFailure? FinalCheck, string? TypecheckNote, bool TimedOut, double Seconds,
    PlanRecord Plan, PlanStep Step);
