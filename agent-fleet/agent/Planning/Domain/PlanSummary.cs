using System.Text.Json.Serialization;

namespace AgentFleet;

internal sealed record PlanSummary(
    string Id,
    string Title,
    string Status,
    int StepsDone,
    int StepsTotal,
    DateTimeOffset UpdatedUtc,
    string? ContextId = null,
    int StepsParked = 0,
    IReadOnlyList<ParkedStepSummary>? ParkedSteps = null,
    [property: JsonConverter(typeof(NullablePlanEvidenceJsonConverter))] PlanEvidence? Evidence = null);

internal sealed record ParkedStepSummary(
    int StepId,
    string Title,
    DateTimeOffset? ParkedAtUtc,
    string? Cause);
