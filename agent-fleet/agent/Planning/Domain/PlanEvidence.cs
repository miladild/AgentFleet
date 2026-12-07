using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>
/// How well a finished step was checked: by its own check alone, or also by a second reader who agreed with it.
/// </summary>
[JsonConverter(typeof(PlanEvidenceJsonConverter))]
internal enum PlanEvidence
{
    /// <summary>The step's own check passed and no second reader looked at the code.</summary>
    OwnCheckOnly,
    /// <summary>The step's own check passed and a second reader agreed with it.</summary>
    SecondOpinionAgreed
}

/// <summary>The text and the rules that describe a step's or a plan's evidence level.</summary>
internal static class PlanEvidenceRules
{
    /// <summary>The one-line evidence statement shown with a plan.</summary>
    public static string Detail(PlanEvidence evidence) => evidence switch
    {
        PlanEvidence.OwnCheckOnly => "Evidence: own check only; no independent review.",
        PlanEvidence.SecondOpinionAgreed => "Evidence: own check and a second opinion agreed.",
        _ => throw new ArgumentOutOfRangeException(nameof(evidence))
    };

    /// <summary>
    /// The weakest evidence across a plan's steps, or null while any step is not done or has no evidence yet.
    /// </summary>
    public static PlanEvidence? Weakest(IReadOnlyList<PlanStep> steps)
    {
        if (steps.Count == 0 || steps.Any(step => !step.IsDone || step.Evidence is null))
            return null;

        return steps.Any(step => step.Evidence == PlanEvidence.OwnCheckOnly)
            ? PlanEvidence.OwnCheckOnly
            : PlanEvidence.SecondOpinionAgreed;
    }

    /// <summary>Whether the run log holds a review of the step's attempt that passed (the review's own run-log event, written by the step runner).</summary>
    public static bool ReviewPassedIn(PlanRecord plan, int stepId, int attempt) =>
        plan.Events?.Any(e => e.Kind == RunEventKind.StepReview && e.StepId == stepId &&
            e.Attempt == attempt && e.FailureClass == "Passed") == true;
}
