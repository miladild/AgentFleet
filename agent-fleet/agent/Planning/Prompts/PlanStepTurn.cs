namespace AgentFleet;

/// <summary>The step a prompt is written for: its plan, the step, the attempt number, the last failure and the file context offered.</summary>
internal sealed record PlanStepTurn(PlanRecord Plan, PlanStep Step, int Attempt, string? LastFailure, string? FileContext = null);
