using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The built-in tools a model can be offered: their descriptions (shown to the model and in the Config panel) and the AI
/// functions that run them. Which of them are switched on is decided per request by the tool registry. This part holds the
/// sandbox tool and the list of everything offered.
/// </summary>
internal static partial class BuiltInTools
{
    [Description("""
        Runs code in a locked-down, throwaway Docker container and returns its combined
        stdout/stderr and exit code. The container has
        no persistent state (destroyed after this call), runs as a non-root user with a
        read-only root filesystem and all Linux capabilities dropped, and is subject to
        a short execution timeout - anything still running when it expires is killed.
        It does have outbound network access, so package installs (pip/npm) work.
        """)]
    static async Task<string> RunSandboxedCodeAsync(
        SandboxHolder sandbox,
        [Description("One of: python, bash, javascript (or node, same as javascript).")] string language,
        [Description("The code to run. Sent to the interpreter's stdin, not a shell - no need to escape quotes.")] string code,
        CancellationToken cancellationToken)
    {
        if (WorkerWorkspaceContext.Current is not null)
        {
            return "Error: the Docker code sandbox runs on the hub and is unavailable during a worker plan step. Use run_command to execute checks in the selected worker workspace.";
        }

        if (sandbox.Executor is not { } executor)
        {
            return "Error: the code sandbox is switched off. The user can set it up in the web UI under Config, Sandbox.";
        }

        SandboxExecutionResult result = await executor.ExecuteAsync(language, code, cancellationToken);
        if (result.Error is not null)
        {
            return $"Error: {result.Error}";
        }

        return $"Exit code: {result.ExitCode}\n{result.Output}";
    }

    private static AITool CreateSandboxTool(SandboxHolder sandbox, Dictionary<string, string> toolDescriptions) =>
        AIFunctionFactory.Create(
            (string language, string code, CancellationToken cancellationToken) =>
                RunSandboxedCodeAsync(sandbox, language, code, cancellationToken),
            name: "run_sandboxed_code",
            description: toolDescriptions["run_sandboxed_code"]);

    /// <summary>
    /// Builds the built-in tools. The plan tools are created by the caller, because the plan runner and the
    /// endpoints use them too; it passes the function that builds their group once the descriptions exist.
    /// </summary>
    public static (Dictionary<string, string> Descriptions, (string Name, AITool Tool)[] Tools, AITool BlockedByPlanTool) Create(
        SandboxHolder sandbox,
        FleetContextJournal contextJournal,
        WebToolServices webServices,
        ShellToolSettings shell,
        Func<Dictionary<string, string>, Dictionary<string, AITool>> createPlanTools)
    {
        (FleetConfigStore fleetConfigStore, IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory) = webServices;
        (HubShellOptions shellOptions, Microsoft.Extensions.Logging.ILogger shellLogger) = shell;
        Dictionary<string, string> toolDescriptions = CreateDescriptions();

        Dictionary<string, AITool> aiTools = new(StringComparer.Ordinal) { ["run_sandboxed_code"] = CreateSandboxTool(sandbox, toolDescriptions) };
        foreach (Dictionary<string, AITool> group in new[]
        {
            CreateFileReadingTools(toolDescriptions),
            CreateFileChangingTools(toolDescriptions),
            CreateCommandTools(toolDescriptions, shellOptions, shellLogger),
            CreateWebTools(toolDescriptions, fleetConfigStore, httpClientFactory, loggerFactory),
            createPlanTools(toolDescriptions),
            CreateContextTools(toolDescriptions, contextJournal),
        })
        {
            foreach (KeyValuePair<string, AITool> tool in group)
            {
                aiTools.Add(tool.Key, tool.Value);
            }
        }

        // The stand-in plan mode swaps in for a call it refuses (see PlanGate). It is always present
        // and never offered to the model, so it is not part of the user-facing tool list.
        AITool blockedByPlanTool = AIFunctionFactory.Create(
            (string tool) => BlockedByPlan.Message(tool),
            name: BlockedByPlan.ToolName,
            description: "Internal stand-in for a call that plan mode refused. Never call this yourself.");

        return (toolDescriptions, OfferedTools(aiTools), blockedByPlanTool);
    }

    // Every built-in tool is given to the agent; which of them are switched on, and which MCP servers are
    // connected, is decided per request by the tool registry (DynamicToolsChatClient), so a change saved in
    // the Config panel applies to the next message without a restart. A switched-off tool is removed from
    // the request itself, so the model cannot call it whatever the instructions say.
    private static (string Name, AITool Tool)[] OfferedTools(Dictionary<string, AITool> aiTools) =>
    [
        ("run_sandboxed_code", aiTools["run_sandboxed_code"]),
        ("read_file", aiTools["read_file"]),
        ("write_file", aiTools["write_file"]),
        ("edit_file", aiTools["edit_file"]),
        ("list_directory", aiTools["list_directory"]),
        ("find_files", aiTools["find_files"]),
        ("search_files", aiTools["search_files"]),
        ("run_git_command", aiTools["run_git_command"]),
        ("run_command", aiTools["run_command"]),
        ("web_search", aiTools["web_search"]),
        ("web_fetch", aiTools["web_fetch"]),
        ("project_overview", aiTools["project_overview"]),
        ("move_file", aiTools["move_file"]),
        ("delete_file", aiTools["delete_file"]),
        ("http_request", aiTools["http_request"]),
        ("propose_plan", aiTools["propose_plan"]),
        ("get_plan", aiTools["get_plan"]),
        ("report_blocker", aiTools["report_blocker"]),
        ("dispute_test", aiTools["dispute_test"]),
        ("propose_check", aiTools["propose_check"]),
        ("validate_diagram", aiTools["validate_diagram"]),
        ("record_decision", aiTools["record_decision"]),
        ("search_context", aiTools["search_context"])
    ];
}
