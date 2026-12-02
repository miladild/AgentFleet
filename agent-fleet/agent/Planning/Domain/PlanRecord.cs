using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>
/// A plan is a durable artifact, not chat text: it is saved as a file, shown to the user
/// for approval, and then worked through step by step with each step's own verify command
/// deciding whether it counts as done.
/// </summary>
internal sealed partial record PlanRecord(
    string Id,
    string Title,
    string Goal,
    string Status,
    string? WorkingDirectory,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> OpenQuestions,
    IReadOnlyList<string> Risks,
    string? Diagram,
    string? DiagramNote,
    IReadOnlyList<PlanStep> Steps,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    DateTimeOffset? ApprovedUtc,
    IReadOnlyList<PlanRunEvent>? Events = null,
    string? ExportedPlanPath = null,
    string? ContextId = null,
    string? RecoveryScope = null,
    DateTimeOffset? RunDeadlineUtc = null,
    string? HealChecks = null,
    int? AutoRetries = null,
    string? Review = null,
    IReadOnlyList<PlanRequirement>? Requirements = null,
    IReadOnlyList<PlanFrozenTestSet>? FrozenTests = null)
{
    /// <summary>The weakest evidence across the steps; null until every step is done.</summary>
    [JsonConverter(typeof(NullablePlanEvidenceJsonConverter))]
    public PlanEvidence? Evidence => PlanEvidenceRules.Weakest(Steps);
}
