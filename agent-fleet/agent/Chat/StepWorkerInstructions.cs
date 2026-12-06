using System.Text;

namespace AgentFleet;

/// <summary>
/// The system text a model carrying out one plan step receives in place of the chat agent's. The chat text describes about ten
/// tools a step worker is never offered and costs a small context window several hundred tokens, so a step worker is told only
/// what it needs: the step is its whole job, which files it may change, which tools it has, and when to stop. Each tool is
/// described only when it is in the list actually offered on the request, so the text never mentions a tool the worker cannot call.
/// </summary>
internal static class StepWorkerInstructions
{
    /// <summary>
    /// Builds the text for a worker offered the given tools. The names are those on the request, after the tool policy filtered them.
    /// A name this text has no advice for is listed with the others and described no further.
    /// </summary>
    public static string Build(IEnumerable<string> offeredTools)
    {
        HashSet<string> offered = new(offeredTools, StringComparer.Ordinal);
        var text = new StringBuilder();
        text.AppendLine("You carry out one step of an approved plan. The step text and the failing check are in the message.");
        text.AppendLine("- Change only the files the step lists. Do not delete project data.");
        if (offered.Count == 0)
        {
            text.AppendLine("- You have no tools this turn: answer from the text you were given.");
        }
        else
        {
            text.AppendLine("- Use only these tools: " + string.Join(", ", offered.OrderBy(name => name, StringComparer.Ordinal)) + ". No other tool exists.");
        }

        AppendEditAdvice(text, offered);
        if (offered.Contains("search_files") || offered.Contains("find_files"))
        {
            text.AppendLine("- Look things up with " + string.Join(" or ", new[] { "search_files", "find_files" }.Where(offered.Contains)) + " instead of guessing paths.");
        }

        if (offered.Contains("run_command"))
        {
            text.AppendLine("- run_command runs the project's own tools. The fleet runs the step's check itself after your turn.");
        }

        if (offered.Contains("report_blocker"))
        {
            text.AppendLine("- If the step cannot be done, call report_blocker with the reason instead of guessing.");
        }

        if (offered.Contains(TestDispute.Tool))
        {
            text.AppendLine($"- Call {TestDispute.Tool} only when a frozen test itself is wrong.");
        }

        text.Append("- Stop as soon as the check passes. Answer in a few words.");
        return text.ToString();
    }

    private static void AppendEditAdvice(StringBuilder text, HashSet<string> offered)
    {
        bool edit = offered.Contains("edit_file");
        bool write = offered.Contains("write_file");
        bool read = offered.Contains("read_file");
        if (edit && write)
        {
            text.AppendLine((read ? "- Read a file, then change it with edit_file and its exact old text. " : "- Change a file with edit_file and its exact old text. ") +
                "Use write_file only for a new file or a complete rewrite.");
        }
        else if (edit)
        {
            text.AppendLine("- Change a file with edit_file and its exact old text" + (read ? " after you read it." : "."));
        }
        else if (write)
        {
            text.AppendLine("- Change a file by writing it whole with write_file" + (read ? " after you read it." : "."));
        }
    }
}
