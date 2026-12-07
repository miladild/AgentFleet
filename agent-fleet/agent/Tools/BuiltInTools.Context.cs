using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The built-in tools the fleet offers its models. This part holds the context tools, which pin a decision in the
/// conversation's durable record and search that record. The other parts hold the remaining tool groups.
/// </summary>
internal static partial class BuiltInTools
{
    // Tools that pin decisions in the conversation's durable record and search it.
    private static Dictionary<string, AITool> CreateContextTools(
        Dictionary<string, string> toolDescriptions,
        FleetContextJournal contextJournal)
    {
        var contextTools = new ContextTools(contextJournal);

        AITool recordDecisionTool = AIFunctionFactory.Create(
            (string decision, string? reason = null, string? category = null) => contextTools.RecordDecision(decision, reason, category),
            name: "record_decision",
            description: toolDescriptions["record_decision"]);

        AITool searchContextTool = AIFunctionFactory.Create(
            (string query, int? limit = null) => contextTools.SearchContext(query, limit),
            name: "search_context",
            description: toolDescriptions["search_context"]);
        return new Dictionary<string, AITool>(StringComparer.Ordinal)
        {
            ["record_decision"] = recordDecisionTool,
            ["search_context"] = searchContextTool,
        };
    }
}
