namespace AgentFleet;

/// <summary>Which parts of the step prompt apply: a parallel group, the durable plan record, and the step guidance.</summary>
internal sealed record PlanStepOptions(bool ParallelGroup = false, bool DurableContext = false, bool StepGuidance = false);
