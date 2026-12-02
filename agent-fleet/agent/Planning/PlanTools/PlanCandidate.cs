namespace AgentFleet;

/// <summary>The parts of a proposed plan that the review reads: its goal, scope, parsed steps and requirement texts, and whether the model that writes the plan made it.</summary>
internal sealed record PlanCandidate(
    string Goal,
    string? WorkingDirectory,
    List<PlanStepInput> Steps,
    List<string>? RequirementTexts,
    bool PlannerProposed);
