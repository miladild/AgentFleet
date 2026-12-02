using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// One propose_plan call as the tool received it: the text, the notes in the shapes the model sent them, the steps and
/// requirements still raw, and whether the model that writes the plan made it.
/// </summary>
internal sealed record PlanProposal(
    PlanProposalText Text,
    PlanProposalNotes Notes,
    JsonElement? Steps,
    JsonElement? Requirements,
    bool PlannerProposed);

/// <summary>The title, goal, project folder and diagram the model that writes the plan sent.</summary>
internal sealed record PlanProposalText(string Title, string Goal, string? WorkingDirectory, string? Diagram);

/// <summary>The assumptions, open questions and risks the model that writes the plan listed, in the shapes the model sent them.</summary>
internal sealed record PlanProposalNotes(JsonElement? Assumptions, JsonElement? OpenQuestions, JsonElement? Risks);
