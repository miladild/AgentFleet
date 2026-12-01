using System.Text.Json.Serialization;

namespace AgentFleet;

internal sealed partial record PlanStep(
    int Id,
    string Title,
    string Detail,
    IReadOnlyList<string> Files,
    string? Verify,
    string Tier,
    string Status,
    string? Note,
    int Attempts,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? CompletedUtc,
    string? ParallelGroup = null,
    string? Machine = null,
    bool RetrySafe = false,
    string? OriginalVerify = null,
    IReadOnlyList<int>? DependsOn = null,
    int? AutoRetries = null,
    string? Rescue = null,
    string? Review = null,
    [property: JsonConverter(typeof(NullablePlanEvidenceJsonConverter))] PlanEvidence? Evidence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null);
