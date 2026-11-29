using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgentFleet;

// The built-in tools a model can be offered: their descriptions (shown to the model and in the Config
// panel) and the AI functions that run them. Which of them are switched on is decided per request by
// the tool registry.
internal static class BuiltInTools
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

    /// <summary>
    /// Builds the built-in tools. The plan tools are created by the caller, because the plan runner and the
    /// endpoints use them too.
    /// </summary>
    public static (Dictionary<string, string> Descriptions, (string Name, AITool Tool)[] Tools, AITool BlockedByPlanTool) Create(
        SandboxHolder sandbox,
        FleetContextJournal contextJournal,
        FleetConfigStore fleetConfigStore,
        IHttpClientFactory httpClientFactory,
        HubShellOptions shellOptions,
        Microsoft.Extensions.Logging.ILogger shellLogger,
        ILoggerFactory loggerFactory,
        PlanTools planTools)
    {
        // Single source of truth for each tool's description - used both for the AITool
        // itself (what the model reads) and the /api/fleet-config response (what the Config
        // panel shows), so the UI never drifts from what the model was actually told.
        Dictionary<string, string> toolDescriptions = new(StringComparer.Ordinal)
        {
            ["run_sandboxed_code"] = "Runs code in a locked-down, throwaway Docker container on the hub. During worker plan steps, use run_command for checks on the selected worker.",
            ["read_file"] = "Reads a text file from the local project. During an approved plan step, this is the selected worker's staged project; otherwise it is the hub filesystem. For a large file, pass startLine and endLine (1-based, inclusive).",
            ["write_file"] = "Writes a text file in the local project. During an approved plan step, writes only inside the selected worker's staged project; otherwise writes on the hub. Use edit_file for a small change to an existing file.",
            ["edit_file"] = "Changes part of an existing file by replacing exact text: oldText must match the file exactly (including indentation) and appear only once, unless replaceAll is true. " +
                "Prefer this over write_file for any change to an existing file - it is faster and cannot accidentally drop the rest of the file. Read the file first so oldText is copied exactly.",
            ["list_directory"] = "Lists files and subdirectories in the local project. During an approved plan step, this is the selected worker's staged project; otherwise it is the hub filesystem.",
            ["find_files"] = "Finds files by name with a glob pattern such as \"*.cs\" or \"src/**/*.tsx\" under a directory and returns their relative paths. Skips node_modules, bin, obj, .git and similar folders.",
            ["search_files"] = "Searches file contents under a directory for a regular expression, like grep -rn, and returns matching lines as path:line: text. " +
                "Skips binary files and folders such as node_modules, bin, obj and .git. Optionally restrict it with fileGlob (for example \"*.cs\") and ignoreCase.",
            ["run_git_command"] = "Runs a git command (e.g. \"status\", \"diff\", \"log --oneline -10\") in the local project. During an approved plan step, it runs in the selected worker's isolated staged project, with local-only git metadata and no remote history; otherwise on the hub.",
            ["run_command"] = "Runs a shell command in the local project. During an approved plan step, it runs on the selected worker in its isolated staged project; otherwise on the hub. " +
                "This includes invoking any CLI toolchain already installed on the current execution machine: dotnet (new/build/run/test, " +
                "including Blazor/ASP.NET Core/console/WPF projects), npm/yarn/pnpm, pip, cargo, go, mvn/gradle, " +
                "docker, or anything else runnable from its shell. If a request needs a " +
                "toolchain's CLI and it's plausibly installed, call this instead of concluding the fleet \"doesn't " +
                "support\" that language or framework. Plan commands run as the configured limited worker account; ordinary chat commands run as the local Fleet account.",
            ["propose_plan"] = "Saves a plan for the user to review and approve before any change is made. Use it in plan mode after exploring the code. It does not start the work; the plan then waits for the user's approval. " +
                "When the user points to a plan file in the fleet's plan format (\"## Step 1: title\" sections with \"- Tier:\", \"- Files:\" and \"- Check:\" lines), pass only title and planFile (its full path): the fleet reads the steps from the file exactly as written. " +
                "Arguments: title (short), goal (one or two sentences), workingDirectory (the project folder), assumptions (array of strings), openQuestions (array of strings, empty if none), " +
                "risks (array of strings), diagram (optional Mermaid source with every node label in double quotes), and steps: an array of objects, each with title, detail (specific enough for a smaller model to do without the rest of the conversation), " +
                "files (array of the files it touches), verify (a shell command that fails if the step did not work, such as \"dotnet build\" or \"node --test\"), tier (heavy, standard or light), and optional parallelGroup. " +
                "Only label consecutive steps with the same parallelGroup when they are independent and touch disjoint files; otherwise omit it. " +
                "A step may also list dependsOn, the numbers of the earlier steps it needs finished first (for example [1,3]); leave it out for the usual chain, where each step needs the one before it, and the last step always needs all of them. " +
                "Use it only for steps that are truly independent of their neighbours, so that one step that gets stuck holds back only the steps that need it. " +
                "Example: {\"title\":\"Add two helpers\",\"goal\":\"...\",\"workingDirectory\":\"C:\\\\proj\",\"assumptions\":[\"...\"],\"openQuestions\":[],\"risks\":[\"...\"],\"steps\":[" +
                "{\"title\":\"Add slugify and its test\",\"detail\":\"...\",\"files\":[\"src/slug.js\",\"test/slug.test.js\"],\"verify\":\"node --test test/slug.test.js\",\"tier\":\"standard\",\"parallelGroup\":\"helpers\"}," +
                "{\"title\":\"Add titleCase and its test\",\"detail\":\"...\",\"files\":[\"src/title.js\",\"test/title.test.js\"],\"verify\":\"node --test test/title.test.js\",\"tier\":\"light\",\"parallelGroup\":\"helpers\"}," +
                "{\"title\":\"Export both and run every test\",\"detail\":\"...\",\"files\":[\"src/index.js\"],\"verify\":\"npm test\",\"tier\":\"light\"}]} ",
            ["get_plan"] = "Shows a plan, its status and how far each step has got. Without a planId it shows the most recent plan that is waiting or in progress.",
            ["record_decision"] = "Pins a decision or constraint in the durable record of this conversation so every agent that continues the work receives it, even on another machine or after a restart. " +
                "Use it for choices later work must follow (a library, a file layout, a naming rule, an interface, something the user decided). category is decision or constraint. Keep it to one clear sentence. " +
                "Do not pin what a system message already lists as pinned, and do not pin routine facts or guesses. " +
                "Never call it for a greeting, small talk or a question that decides nothing.",
            ["report_blocker"] = "For a model carrying out a plan step: tells the fleet that the step's approved check cannot pass whatever you do, or that the machine, not your code, is what stops the work. " +
                "kind is check_cannot_pass (the check never exits, the shell cannot parse it, it names a program or file that does not exist), environment, missing_dependency or other. " +
                "evidence is the exact line of output, or the name of the file, that shows it, copied as it is. It is only a hint: the fleet reads the check's own output and decides, and never takes your word alone. " +
                "Do not call it because tests fail or the work is hard; a failing test or a compiler error is your work to fix. At most once per turn.",
            ["dispute_test"] = "For a model carrying out a plan step whose approved check fails on a frozen test: says that a test an earlier step fixed is wrong. " +
                "tests names the test or tests you believe are wrong, as the check printed them; reason is the specific assertion or value that is wrong and what the task says instead. " +
                "The fleet asks another model to rule on it, and the test is corrected only if that model agrees; until then keep to the test as it stands. Do not call it for a failure in code you wrote, a compiler error, or a test you added yourself.",
            ["propose_check"] = "For the auditor of a step's check only: proposes the command that replaces a broken check. check is one line that finishes by itself; why is one sentence. " +
                "The fleet tests the proposal against its own rules and may refuse it.",
            ["search_context"] = "Searches this conversation's durable record (messages, tool calls and results, decisions, checks) for a word or phrase and returns matching entries with their event ids. Use it to recover something said or done earlier instead of guessing.",
            ["validate_diagram"] = "Checks Mermaid source with the real Mermaid parser, applies safe formatting fixes, and returns the corrected source with a valid, invalid, or unchecked result.",
            ["web_search"] = "Searches the public internet and returns a numbered list of results (title, URL, snippet). " +
                "Use this whenever you need current information, documentation, or anything you're not certain about, " +
                "instead of guessing a URL or answering from memory alone - use web_fetch on the most relevant result " +
                "afterward to actually read it. Never put file contents, secrets or code in a search query.",
            ["web_fetch"] = "Fetches a URL and returns its readable text content (HTML tags, scripts, and styles stripped) " +
                "- not raw markup. Use this to actually read a page found via web_search, or any URL you already have.",
            ["project_overview"] = "Shows a local project folder at a glance. In chat it includes build/test hints from project manifests; in a plan step it shows the selected worker's staged tree, so use read_file on manifests or the README for details. " +
                "Dependency and build folders are skipped. Use it first on an unfamiliar project instead of listing folders one by one.",
            ["move_file"] = "Moves or renames a file in the local project. During a plan step, operates in the selected worker workspace. Creates destination parent folders and refuses replacement unless overwrite is true.",
            ["delete_file"] = "Deletes one file or an empty folder in the local project. During a plan step, operates in the selected worker workspace.",
            ["http_request"] = "Sends an HTTP request (GET, POST, PUT, PATCH, DELETE) from the hub to any URL, including a local server such as http://localhost:5000, and returns the status, " +
                "main headers and the raw body (JSON pretty-printed). During worker plan steps, use run_command on the selected worker for requests from that machine. Use web_fetch to read a web page. " +
                "headers is optional, one \"Name: value\" per line; body is sent as JSON when it looks like JSON."
        };

        AITool sandboxTool = AIFunctionFactory.Create(
            (string language, string code, CancellationToken cancellationToken) =>
                RunSandboxedCodeAsync(sandbox, language, code, cancellationToken),
            name: "run_sandboxed_code",
            description: toolDescriptions["run_sandboxed_code"]);

        var contextTools = new ContextTools(contextJournal);

        AITool recordDecisionTool = AIFunctionFactory.Create(
            (string decision, string? reason = null, string? category = null) => contextTools.RecordDecision(decision, reason, category),
            name: "record_decision",
            description: toolDescriptions["record_decision"]);

        AITool searchContextTool = AIFunctionFactory.Create(
            (string query, int? limit = null) => contextTools.SearchContext(query, limit),
            name: "search_context",
            description: toolDescriptions["search_context"]);

        AITool readFileTool = AIFunctionFactory.Create(
            (string path, int? startLine = null, int? endLine = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.ReadFileAsync(path, startLine, endLine, cancellationToken),
            name: "read_file",
            description: toolDescriptions["read_file"]);

        AITool editFileTool = AIFunctionFactory.Create(
            (string path, string oldText, string newText, bool? replaceAll = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken),
            name: "edit_file",
            description: toolDescriptions["edit_file"]);

        AITool findFilesTool = AIFunctionFactory.Create(
            (string pattern, string? path = null) => WorkspaceTools.FindFiles(pattern, path),
            name: "find_files",
            description: toolDescriptions["find_files"]);

        AITool searchFilesTool = AIFunctionFactory.Create(
            (string pattern, string? path = null, string? fileGlob = null, bool? ignoreCase = null) =>
                WorkspaceTools.SearchFiles(pattern, path, fileGlob, ignoreCase),
            name: "search_files",
            description: toolDescriptions["search_files"]);

        AITool writeFileTool = AIFunctionFactory.Create(
            (string path, string content, CancellationToken cancellationToken) =>
                WorkspaceTools.WriteFileAsync(path, content, cancellationToken),
            name: "write_file",
            description: toolDescriptions["write_file"]);

        AITool listDirectoryTool = AIFunctionFactory.Create(
            (string path) => WorkspaceTools.ListDirectory(path),
            name: "list_directory",
            description: toolDescriptions["list_directory"]);

        AITool runGitCommandTool = AIFunctionFactory.Create(
            (string repositoryPath, string arguments, CancellationToken cancellationToken) =>
                WorkspaceTools.RunGitCommandAsync(repositoryPath, arguments, shellOptions, shellLogger, cancellationToken),
            name: "run_git_command",
            description: toolDescriptions["run_git_command"]);

        AITool runCommandTool = AIFunctionFactory.Create(
            (string command, string? workingDirectory = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.RunCommandAsync(command, workingDirectory, shellOptions, shellLogger, cancellationToken),
            name: "run_command",
            description: toolDescriptions["run_command"]);

        Microsoft.Extensions.Logging.ILogger webLogger = loggerFactory.CreateLogger("AgentFleet.Web");

        AITool webSearchTool = AIFunctionFactory.Create(
            (string query, int? maxResults = null, CancellationToken cancellationToken = default) =>
                WebTools.SearchWebAsync(query, maxResults, httpClientFactory, webLogger, cancellationToken),
            name: "web_search",
            description: toolDescriptions["web_search"]);

        AITool webFetchTool = AIFunctionFactory.Create(
            (string url, CancellationToken cancellationToken) =>
                WebTools.FetchUrlAsync(url, fleetConfigStore.Current, webLogger, cancellationToken),
            name: "web_fetch",
            description: toolDescriptions["web_fetch"]);

        AITool projectOverviewTool = AIFunctionFactory.Create(
            ([Description("The project's folder")] string path, [Description("How many folder levels to show, 1 to 6 (default 3)")] int? depth = null) =>
                WorkspaceTools.ProjectOverview(path, depth),
            name: "project_overview",
            description: toolDescriptions["project_overview"]);

        AITool moveFileTool = AIFunctionFactory.Create(
            (string source, string destination, bool? overwrite = null) => WorkspaceTools.MoveFile(source, destination, overwrite),
            name: "move_file",
            description: toolDescriptions["move_file"]);

        AITool deleteFileTool = AIFunctionFactory.Create(
            (string path) => WorkspaceTools.DeleteFile(path),
            name: "delete_file",
            description: toolDescriptions["delete_file"]);

        AITool httpRequestTool = AIFunctionFactory.Create(
            async (string url, string? method = null, [Description("Optional, one \"Name: value\" per line")] string? headers = null, string? body = null, CancellationToken cancellationToken = default) =>
                WorkerWorkspaceContext.Current is not null
                    ? "Error: http_request originates on the hub and is unavailable during worker plan steps. Use run_command for requests from the selected worker."
                    : await ProjectTools.HttpRequestAsync(url, method, headers, body, httpClientFactory, webLogger, cancellationToken),
            name: "http_request",
            description: toolDescriptions["http_request"]);

        AITool proposePlanTool = AIFunctionFactory.Create(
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
                    ? planTools.ProposePlanFromFileAsync(planFile, cancellationToken)
                    : planTools.ProposePlanAsync(title, string.IsNullOrWhiteSpace(goal) ? title : goal, workingDirectory, assumptions, openQuestions, risks, diagram, steps, cancellationToken, requirements: requirements),
            name: "propose_plan",
            description: toolDescriptions["propose_plan"]);

        // Offered to plan step models (report_blocker) and to the check auditor (propose_check) only, by PlanRunnerToolPolicy.Offers.
        // Neither does anything itself: the runner reads the call from the model's reply and decides.
        AITool disputeTestTool = AIFunctionFactory.Create(
            ([Description("The frozen test or tests the model believes are wrong, as the check printed them")] string tests,
                [Description("The specific assertion or value that is wrong, and what the task says instead")] string reason) =>
                "Noted. The fleet asks another model to rule on the test after your turn; carry on with the step.",
            name: "dispute_test",
            description: toolDescriptions["dispute_test"]);

        AITool reportBlockerTool = AIFunctionFactory.Create(
            ([Description("check_cannot_pass, environment, missing_dependency or other")] string kind,
                [Description("The exact output line or file name that shows it, copied as it is")] string evidence) =>
                "Noted. The fleet reads the check's own output after your turn and decides what it means; carry on with the step.",
            name: "report_blocker",
            description: toolDescriptions["report_blocker"]);

        AITool proposeCheckTool = AIFunctionFactory.Create(
            ([Description("One line: the command that replaces the broken check")] string check,
                [Description("One sentence: what was wrong with the old check")] string why) =>
                "Received. The fleet tests the proposal against its own rules; there is nothing more to do.",
            name: "propose_check",
            description: toolDescriptions["propose_check"]);

        AITool getPlanTool = AIFunctionFactory.Create(
            (string? planId = null) => planTools.GetPlan(planId),
            name: "get_plan",
            description: toolDescriptions["get_plan"]);

        AITool validateDiagramTool = AIFunctionFactory.Create(
            (string code, CancellationToken cancellationToken) => planTools.ValidateDiagramAsync(code, cancellationToken),
            name: "validate_diagram",
            description: toolDescriptions["validate_diagram"]);

        // Every built-in tool is given to the agent; which of them are switched on, and which MCP servers are
        // connected, is decided per request by the tool registry (DynamicToolsChatClient), so a change saved in
        // the Config panel applies to the next message without a restart. A switched-off tool is removed from
        // the request itself, so the model cannot call it whatever the instructions say.
        (string Name, AITool Tool)[] builtInTools =
        [
            ("run_sandboxed_code", sandboxTool),
            ("read_file", readFileTool),
            ("write_file", writeFileTool),
            ("edit_file", editFileTool),
            ("list_directory", listDirectoryTool),
            ("find_files", findFilesTool),
            ("search_files", searchFilesTool),
            ("run_git_command", runGitCommandTool),
            ("run_command", runCommandTool),
            ("web_search", webSearchTool),
            ("web_fetch", webFetchTool),
            ("project_overview", projectOverviewTool),
            ("move_file", moveFileTool),
            ("delete_file", deleteFileTool),
            ("http_request", httpRequestTool),
            ("propose_plan", proposePlanTool),
            ("get_plan", getPlanTool),
            ("report_blocker", reportBlockerTool),
            ("dispute_test", disputeTestTool),
            ("propose_check", proposeCheckTool),
            ("validate_diagram", validateDiagramTool),
            ("record_decision", recordDecisionTool),
            ("search_context", searchContextTool)
        ];

        // The stand-in plan mode swaps in for a call it refuses (see PlanGate). It is always present
        // and never offered to the model, so it is not part of the user-facing tool list.
        AITool blockedByPlanTool = AIFunctionFactory.Create(
            (string tool) => PlanGate.BlockedMessage(tool),
            name: PlanGate.BlockedToolName,
            description: "Internal stand-in for a call that plan mode refused. Never call this yourself.");

        return (toolDescriptions, builtInTools, blockedByPlanTool);
    }
}
