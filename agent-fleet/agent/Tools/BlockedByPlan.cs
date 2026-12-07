namespace AgentFleet;

/// <summary>
/// The stand-in tool a refused call is swapped for while plan mode has no approved plan: its name and the text the model reads.
/// It lives with the tools so the tool list can build it without knowing the plan gate; <see cref="PlanGate"/> decides which calls
/// are swapped.
/// </summary>
internal static class BlockedByPlan
{
    /// <summary>The name of the stand-in tool.</summary>
    public const string ToolName = "blocked_by_plan_mode";

    /// <summary>The text the model reads when a call to a tool is refused in planning: what was refused, and what to do instead.</summary>
    /// <param name="tool">The name of the refused tool.</param>
    public static string Message(string tool) =>
        $"Blocked: {tool} is not available to you right now, and nothing was changed. While plan mode has no approved plan you can " +
        "only read and search: explore with read_file, list_directory, find_files and search_files (validate_diagram checks Mermaid syntax), then call propose_plan with the " +
        "complete plan and stop. Once a plan is approved the fleet's plan runner carries it out automatically in the background, so " +
        "do not make the changes yourself.";
}
