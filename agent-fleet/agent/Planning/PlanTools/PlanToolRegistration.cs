using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The plan tools the fleet offers its models: proposing and reading plans, reporting blockers and checks, and validating
/// diagrams. <see cref="BuiltInTools"/> adds the group to the rest of the tool list.
/// </summary>
internal static class PlanToolRegistration
{
    /// <summary>Builds the plan tool group, keyed by tool name.</summary>
    /// <param name="toolDescriptions">The descriptions the model sees, by tool name.</param>
    /// <param name="planTools">The plan tools the functions call.</param>
    public static Dictionary<string, AITool> Create(
        Dictionary<string, string> toolDescriptions,
        PlanTools planTools) => new(StringComparer.Ordinal)
    {
        ["propose_plan"] = CreateProposePlanTool(toolDescriptions, planTools),

        ["get_plan"] = AIFunctionFactory.Create(
            (string? planId = null) => planTools.Proposer.GetPlan(planId),
            name: "get_plan",
            description: toolDescriptions["get_plan"]),

        // Offered to plan step models (report_blocker) and to the check auditor (propose_check) only, by PlanRunnerToolPolicy.Offers.
        // Neither does anything itself: the runner reads the call from the model's reply and decides.
        ["report_blocker"] = AIFunctionFactory.Create(
            ([Description("check_cannot_pass, environment, missing_dependency or other")] string kind,
                [Description("The exact output line or file name that shows it, copied as it is")] string evidence) =>
                "Noted. The fleet reads the check's own output after your turn and decides what it means; carry on with the step.",
            name: "report_blocker",
            description: toolDescriptions["report_blocker"]),

        ["dispute_test"] = AIFunctionFactory.Create(
            ([Description("The frozen test or tests the model believes are wrong, as the check printed them")] string tests,
                [Description("The specific assertion or value that is wrong, and what the task says instead")] string reason) =>
                "Noted. The dispute is written to the run log for the person who reads it; the test stays as it is, so carry on with the step.",
            name: "dispute_test",
            description: toolDescriptions["dispute_test"]),

        ["propose_check"] = AIFunctionFactory.Create(
            ([Description("One line: the command that replaces the broken check")] string check,
                [Description("One sentence: what was wrong with the old check")] string why) =>
                "Received. The fleet tests the proposal against its own rules; there is nothing more to do.",
            name: "propose_check",
            description: toolDescriptions["propose_check"]),

        ["validate_diagram"] = AIFunctionFactory.Create(
            (string code, CancellationToken cancellationToken) => planTools.Diagrams.ValidateDiagramAsync(code, cancellationToken),
            name: "validate_diagram",
            description: toolDescriptions["validate_diagram"]),
    };

    private static AITool CreateProposePlanTool(Dictionary<string, string> toolDescriptions, PlanTools planTools) =>
        AIFunctionFactory.Create(
            // The descriptions are not decoration: a raw JsonElement parameter is described to the model as
            // the schema literal "true" (anything), and Ollama refuses a tool whose property is not an
            // object. A description makes each one an object, and tells the model what to send.
            (string title,
                [Description("One or two sentences: what the plan achieves")] string? goal = null,
                string? workingDirectory = null,
                [Description("Array of strings: what you are assuming")] System.Text.Json.JsonElement? assumptions = null,
                [Description("Array of strings: questions for the user, empty if none")] System.Text.Json.JsonElement? openQuestions = null,
                [Description("Array of strings: what could go wrong")] System.Text.Json.JsonElement? risks = null,
                string? diagram = null,
                [Description("Array of step objects, each with title, detail, files (array), verify, tier, and retrySafe. Set retrySafe true only for project-local work and commands that are safe to repeat after a backend restart; otherwise false")] System.Text.Json.JsonElement? steps = null,
                [Description("Full path of a plan file the user pointed to, written in the fleet's plan format (\"## Step 1: title\" sections with Tier, Files and Check lines). The fleet reads every step from the file exactly as written; leave steps empty.")] string? planFile = null,
                [Description("Array of strings, or objects with a text field: each requirement the task states, one per must or should clause, named edge case or example, written so a test can check it. Leave empty for a one-sentence goal")] System.Text.Json.JsonElement? requirements = null,
                CancellationToken cancellationToken = default) =>
                !string.IsNullOrWhiteSpace(planFile)
                    ? planTools.Proposer.ProposePlanFromFileAsync(planFile, cancellationToken)
                    : planTools.Proposer.ProposePlanAsync(title, string.IsNullOrWhiteSpace(goal) ? title : goal, workingDirectory, assumptions, openQuestions, risks, diagram, steps, cancellationToken, requirements: requirements),
            name: "propose_plan",
            description: toolDescriptions["propose_plan"]);
}
