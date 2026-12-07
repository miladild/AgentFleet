using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Limits unattended plan attempts to local project work and read-only fleet context.</summary>
internal static partial class PlanRunnerToolPolicy
{
    /// <summary>The name of the tool a model calls to dispute a frozen test.</summary>
    public const string DisputeToolName = "dispute_test";

    private static readonly HashSet<string> AllowedTools = new(StringComparer.Ordinal)
    {
        "read_file", "write_file", "edit_file", "list_directory", "find_files", "search_files",
        "project_overview", "move_file", "delete_file", "run_command", "run_git_command",
        "get_plan", "search_context", "report_blocker", DisputeToolName
    };

    // Offered to a model carrying out a step only once the step is stuck (see ModelAttemptRunner.WebLookupOffered): the owner wanted a stuck
    // step to look things up rather than rely on what the model knows. Each call is logged in the run log with its query or URL.
    private static readonly HashSet<string> WebLookupTools = new(StringComparer.Ordinal) { "web_search", "web_fetch" };

    /// <summary>Whether a tool is one of the web lookup tools, which are offered only to a stuck step.</summary>
    internal static bool IsWebLookup(string toolName) => WebLookupTools.Contains(toolName);

    /// <summary>The role of a model asked whether a step's check is broken.</summary>
    public const string CheckAuditRole = "check-audit";

    /// <summary>The role of a model that writes the tests of a tests step.</summary>
    public const string TestWriterRole = "test-writer";

    // The auditor reads and proposes. It cannot run a command, write a file or call anything else.
    private static readonly HashSet<string> AuditTools = new(StringComparer.Ordinal)
    {
        "read_file", "list_directory", "find_files", "search_files", "project_overview", "propose_check"
    };

    /// <summary>The role of a model that did not write a step's code and is asked whether the step's requirements are met.</summary>
    public const string StepReviewRole = "step-review";

    /// <summary>The role of a model that did not write a disputed frozen test or the code under it, and rules on it.</summary>
    public const string TestRulingRole = "test-ruling";

    /// <summary>
    /// The same ruler on a machine with a small context window (see MachineProfile): it is offered no tool and answers from the prompt,
    /// which already holds what it needs. One model call instead of a call for each file it would read.
    /// </summary>
    public const string TestRulingPromptOnlyRole = "test-ruling-prompt-only";

    /// <summary>A model asked for a stuck step's files whole (see FileRewrite): it is offered no tool and answers with the files.</summary>
    public const string FileRewriteRole = "file-rewrite";

    // The reviewer and the ruler read. They cannot run a command, write a file or call anything else.
    private static readonly HashSet<string> ReviewTools = new(StringComparer.Ordinal)
    {
        "read_file", "list_directory", "find_files", "search_files", "project_overview"
    };

    /// <summary>
    /// Whether a tool is offered on a plan runner request. report_blocker is for a model carrying out a step and
    /// propose_check for the auditor; neither is offered in chat, and the auditor gets nothing that changes anything.
    /// dispute_test is offered only to a model carrying out an ordinary step, and only when the caller says a frozen
    /// test is in play (disputeOffered), so with the setting off the list is the same as before.
    /// </summary>
    public static bool Offers(string toolName, bool fromRunner, string? role, bool disputeOffered = false, bool webOffered = false)
    {
        if (fromRunner && IsWebLookup(toolName))
        {
            return webOffered && role is null;
        }

        if (fromRunner && role is TestRulingPromptOnlyRole or FileRewriteRole)
        {
            return false;
        }

        if (fromRunner && role is StepReviewRole or TestRulingRole)
        {
            // The reviewer and the ruler are offered the read-only tools and nothing that answers for the step.
            return ReviewTools.Contains(toolName);
        }

        if (toolName == DisputeToolName)
        {
            return fromRunner && role is null && disputeOffered;
        }

        if (toolName is "report_blocker" or "propose_check")
        {
            return fromRunner && (role == CheckAuditRole ? toolName == "propose_check" : toolName == "report_blocker");
        }

        // A model carrying out a step is shown the tools it may call and no others. Showing it every other tool (web search, HTTP
        // requests, the sandbox, diagrams and decision records, all refused if called) would cost about 1000 tokens, and a small
        // model is tempted by what it sees.
        if (fromRunner && role is null or TestWriterRole)
        {
            return AllowedTools.Contains(toolName);
        }

        return !(fromRunner && role == CheckAuditRole) || AuditTools.Contains(toolName);
    }

    /// <summary>The reason a tool call is refused, or null when it may run. The answer depends on the tool, the role of the caller and the command given.</summary>
    public static string? Refusal(string toolName, string? command = null, string? role = null, bool webOffered = false)
    {
        if (IsWebLookup(toolName) && webOffered && role is null)
        {
            return null;
        }

        if (role is not null && IsFixedRole(role))
        {
            return FixedRoleRefusal(toolName, role);
        }

        // dispute_test is offered to an ordinary step only (Offers); a call from any other role is refused, not run.
        if (toolName == DisputeToolName && role is not null)
        {
            return $"Blocked: `{toolName}` is not offered in this role.";
        }

        if (!AllowedTools.Contains(toolName))
        {
            return $"Blocked by unattended plan policy: `{toolName}` is outside the local project tool set. Use project file tools and local checks; external and custom tools need a separate user-approved action.";
        }

        if (toolName == "run_git_command")
        {
            if (CommandRefusal(command) is { } commandRefusal) return commandRefusal;
            string verb = FirstToken(command);
            if (verb.Length == 0 || verb is not ("status" or "diff" or "log" or "show" or "branch" or "ls-files" or "rev-parse" or "grep"))
            {
                return "Blocked by unattended plan policy: Git commands are read-only during a plan. Commits, pushes, resets, and other repository mutations require a separate user-approved action.";
            }
        }

        if (toolName == "run_command") return CommandRefusal(command);
        return null;
    }

    private static bool IsFixedRole(string role) => role is StepReviewRole or TestRulingRole or TestRulingPromptOnlyRole or CheckAuditRole;

    private static string? FixedRoleRefusal(string toolName, string role)
    {
        if (role == StepReviewRole)
        {
            return ReviewTools.Contains(toolName)
                ? null
                : $"Blocked: `{toolName}` is not available while a step is being reviewed. You can read files and answer in words.";
        }

        if (role == TestRulingPromptOnlyRole)
        {
            return $"Blocked: `{toolName}` is not available here. Answer from the text you were given.";
        }

        if (role == TestRulingRole)
        {
            return ReviewTools.Contains(toolName)
                ? null
                : $"Blocked: `{toolName}` is not available while a disputed test is being ruled on. You can read files and answer in words.";
        }

        return AuditTools.Contains(toolName)
            ? null
            : $"Blocked: `{toolName}` is not available while a check is being audited. You can read files and call propose_check.";
    }

    // The file endings a test runner loads: a file with one of these endings is judged by what it registers.
    private static readonly string[] TestFileEndings =
    [
        ".test.ts", ".test.js", ".test.mjs", ".test.cjs", ".test.mts", ".test.cts", ".test.tsx",
        ".spec.ts", ".spec.js", ".spec.tsx", ".spec.mjs", ".spec.mts", ".spec.cjs"
    ];

    // A call that registers a test or a suite: test(, it(, describe(, suite(, or one of them with a member such as test.describe( or test.skip(.
    [GeneratedRegex(@"\b(?:test|it|describe|suite)(?:\.\w+)?\s*\(")]
    private static partial Regex TestRegistration();

    // A block comment or a line comment, in the order they appear. A "//" right after a colon is part of a web address, not a comment.
    [GeneratedRegex(@"/\*[\s\S]*?\*/|(?<!:)//[^\r\n]*")]
    private static partial Regex CommentText();

    /// <summary>
    /// The refusal for a worker's whole-file write (write_file) to a test file whose content registers no test, or null. A script with
    /// top-level code and asserts runs, but the test runner counts no test in it, so the file passes without testing anything. A call
    /// inside a comment does not count. The refusal is the tool's result: nothing is written and the round goes on. A partial edit
    /// (edit_file) is not judged, and neither is any role but the step worker's (the reviewing, auditing and ruling roles cannot write).
    /// </summary>
    public static string? UnregisteredTestFileRefusal(string toolName, string? path, string? content, string? role)
    {
        if (toolName != "write_file" || role is not (null or TestWriterRole) || path is null || content is null)
        {
            return null;
        }

        string fileName = path.Split('/', '\\')[^1];
        if (!TestFileEndings.Any(ending => fileName.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) ||
            TestRegistration().IsMatch(CommentText().Replace(content, " ")))
        {
            return null;
        }

        return "Refused: " + path + " registers no tests, so nothing was written. A test file must register its tests with " +
               "test('name', async () => { ... }) (or it('name', ...)) from the project's test runner: a script with top-level code " +
               "and asserts is not counted as a test. Put the existing code inside test blocks, then write the file again.";
    }

    /// <summary>The reason a shell command may not run during a plan, or null when it may. Git and GitHub commands, machine changes and unsafe paths are refused.</summary>
    public static string? CommandRefusal(string? command) => ScratchCommandPolicy.CommandRefusal(command);

    private static string FirstToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string first = value.TrimStart().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (first.StartsWith("--", StringComparison.Ordinal)) return string.Empty;
        return first.Trim('"', '\'', '/').ToLowerInvariant();
    }
}
