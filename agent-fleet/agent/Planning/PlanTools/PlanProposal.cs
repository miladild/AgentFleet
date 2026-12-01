using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// One propose_plan call as the tool received it: the text, the list arguments in the shapes the model sent them, the steps and
/// requirements still raw, and whether a planner made the plan.
/// </summary>
internal sealed record PlanProposal(
    string Title,
    string Goal,
    string? WorkingDirectory,
    JsonElement? Assumptions,
    JsonElement? OpenQuestions,
    JsonElement? Risks,
    string? Diagram,
    JsonElement? Steps,
    JsonElement? Requirements,
    bool PlannerProposed);
