using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>
/// One row of the plan list: the plan's identity, title and status, how many steps are done, parked and in total, and
/// when it last changed. Evidence is attached only when the plan has some.
/// </summary>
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

/// <summary>A step that is parked in a plan, as the plan list shows it: its id, title, when it was parked and why.</summary>
internal sealed record ParkedStepSummary(
    int StepId,
    string Title,
    DateTimeOffset? ParkedAtUtc,
    string? Cause);
