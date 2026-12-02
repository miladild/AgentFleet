namespace AgentFleet;

/// <summary>One round's ruling context: the plan and step, the attempt's model, the round's run-log scope, the files it changed and the check's output.</summary>
internal sealed record RulingRound(PlanRecord Plan, PlanStep Step, ModelAttemptResult Model, StepEventScope At, IReadOnlyList<string> ChangedFiles,
    string CheckOutput);
