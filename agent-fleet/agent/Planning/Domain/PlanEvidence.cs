using System.Text.Json.Serialization;

namespace AgentFleet;

[JsonConverter(typeof(PlanEvidenceJsonConverter))]
internal enum PlanEvidence
{
    OwnCheckOnly,
    SecondOpinionAgreed
}

internal static class PlanEvidenceRules
{
    public static string Detail(PlanEvidence evidence) => evidence switch
    {
        PlanEvidence.OwnCheckOnly => "Evidence: own check only; no independent review.",
        PlanEvidence.SecondOpinionAgreed => "Evidence: own check and a second opinion agreed.",
        _ => throw new ArgumentOutOfRangeException(nameof(evidence))
    };

    public static PlanEvidence? Weakest(IReadOnlyList<PlanStep> steps)
    {
        if (steps.Count == 0 || steps.Any(step => !step.IsDone || step.Evidence is null))
            return null;

        return steps.Any(step => step.Evidence == PlanEvidence.OwnCheckOnly)
            ? PlanEvidence.OwnCheckOnly
            : PlanEvidence.SecondOpinionAgreed;
    }
}
