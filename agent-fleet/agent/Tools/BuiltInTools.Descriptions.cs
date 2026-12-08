namespace AgentFleet;

/// <summary>
/// The built-in tools, one file per group. This part holds the tool descriptions, the single source that both the model
/// and the Config panel read, so the panel never shows text that differs from what the model was told.
/// </summary>
internal static partial class BuiltInTools
{
    // Single source of truth for each tool's description - used both for the AITool
    // itself (what the model reads) and the /api/fleet-config response (what the Config
    // panel shows), so the UI never drifts from what the model was actually told.
    private static Dictionary<string, string> CreateDescriptions()
    {
        return new(StringComparer.Ordinal)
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
                "The dispute is written to the run log, and a step that cannot pass names the disputed test for the person who reads it; the test is not changed, so keep to it as it stands. Do not call it for a failure in code you wrote, a compiler error, or a test you added yourself.",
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
            ["project_overview"] = "Shows a local project folder at a glance: its folder tree, build/test hints from the project manifests and the start of the README. During a plan step, it shows the selected worker's staged project. " +
                "Dependency and build folders are skipped. Use it first on an unfamiliar project instead of listing folders one by one.",
            ["move_file"] = "Moves or renames a file or folder in the local project. During a plan step, operates in the selected worker workspace. A file moved onto a folder lands inside it. Creates destination parent folders, replaces an existing file only when overwrite is true and never replaces a folder.",
            ["delete_file"] = "Deletes one file or an empty folder in the local project. During a plan step, operates in the selected worker workspace.",
            ["http_request"] = "Sends an HTTP request (GET, POST, PUT, PATCH, DELETE) from the hub to any URL, including a local server such as http://localhost:5000, and returns the status, " +
                "main headers and the raw body (JSON pretty-printed). During worker plan steps, use run_command on the selected worker for requests from that machine. Use web_fetch to read a web page. " +
                "headers is optional, one \"Name: value\" per line; body is sent as JSON when it looks like JSON."
        };
    }
}
