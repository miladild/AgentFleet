using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Finding the fleet-format plan file a conversation refers to: the one the user named, or the one the model that writes
/// the plan read.
/// </summary>
internal static partial class PlanFile
{
    /// <summary>
    /// The plan file a propose_plan call is copying, when the model that writes the plan did not say so itself. Measured:
    /// told to pass planFile, that model read the file and still retyped the steps, shortening each one. A call with no
    /// planFile whose step count matches a fleet-format plan file that the user named, or that model read, in this
    /// conversation takes its steps from that file instead. Null when there is no such file.
    /// </summary>
    public static string? FindTranscribed(IEnumerable<ChatMessage> messages, IDictionary<string, object?> arguments)
    {
        if (arguments.TryGetValue("planFile", out object? given) && !string.IsNullOrWhiteSpace(given?.ToString()))
        {
            return null;
        }

        int proposed = arguments.TryGetValue("steps", out object? steps)
            ? PlanArguments.ToSteps(steps switch
            {
                JsonElement element => element,
                null => null,
                _ => JsonSerializer.SerializeToElement(steps)
            }).Count
            : 0;
        if (proposed == 0)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChatMessage message in messages.Reverse())
        {
            foreach (string path in MentionedFiles(message))
            {
                if (seen.Add(path) && TryReadFleetPlan(path)?.Steps.Count == proposed)
                {
                    return path;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The fleet-format plan file the user's latest message names, until the model that writes the plan has proposed a plan
    /// for it. Measured: told to hand such a file over straight away, that model still read 13 of the project's files first
    /// (101 s on the hub), and a weaker model can loop there and never propose.
    /// </summary>
    public static (string Path, int Steps)? NamedInLatestRequest(IReadOnlyList<ChatMessage> messages)
    {
        int latest = LatestRequest(messages);
        return latest < 0 || messages.Skip(latest + 1).SelectMany(message => message.Contents)
                .Any(content => content is FunctionCallContent { Name: "propose_plan" })
            ? null
            : NamedIn(messages[latest]);
    }

    /// <summary>
    /// The fleet-format plan file the user's latest message names, for a propose_plan call in answer to it. Measured:
    /// even told to hand the file over, the model once read ten project files and proposed a two-step plan of its
    /// own for the file's first step, and FindTranscribed let it through because the step counts differed. A user who
    /// names a plan file wants that plan, so the call gets the file's steps whatever the model that writes the plan typed.
    /// </summary>
    public static string? NamedByLatestRequest(IReadOnlyList<ChatMessage> messages, IDictionary<string, object?> arguments)
    {
        if (arguments.TryGetValue("planFile", out object? given) && !string.IsNullOrWhiteSpace(given?.ToString()))
        {
            return null;
        }

        int latest = LatestRequest(messages);
        return latest < 0 ? null : NamedIn(messages[latest])?.Path;
    }

    private static int LatestRequest(IReadOnlyList<ChatMessage> messages)
    {
        for (int index = messages.Count - 1; index >= 0; index--)
        {
            if (messages[index].Role == ChatRole.User)
            {
                return index;
            }
        }

        return -1;
    }

    private static (string Path, int Steps)? NamedIn(ChatMessage request)
    {
        foreach (string path in MentionedFiles(request).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (TryReadFleetPlan(path) is { } plan)
            {
                return (path, plan.Steps.Count);
            }
        }

        return null;
    }

    // A plan file in the fleet's format: at least half its steps carry a tier or a check.
    private static PlanFileContent? TryReadFleetPlan(string path)
    {
        try
        {
            PlanFileContent plan = Read(path);
            int withFields = plan.Steps.Count(step => step.Verify is not null || step.Tier is not null);
            return withFields * 2 >= plan.Steps.Count ? plan : null;
        }
        catch (Exception exception) when (exception is FormatException or IOException or UnauthorizedAccessException)
        {
            // Not a plan file.
            return null;
        }
    }

    // Markdown files named in what the user wrote, and Markdown files the model read with read_file.
    private static IEnumerable<string> MentionedFiles(ChatMessage message)
    {
        foreach (AIContent content in message.Contents)
        {
            if (message.Role == ChatRole.User && content is TextContent text)
            {
                foreach (Match match in MarkdownPath().Matches(text.Text ?? string.Empty))
                {
                    yield return match.Value.TrimEnd('.', ',', ';', ':', ')');
                }
            }
            else if (content is FunctionCallContent { Name: "read_file" } call &&
                     call.Arguments?.TryGetValue("path", out object? path) == true &&
                     path?.ToString() is { } file &&
                     file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }
    }

    // A drive path (C:\src\PLAN.md) or a rooted Unix path, but not the path part of a URL.
    [GeneratedRegex(@"(?:(?<![\w/])[A-Za-z]:[\\/]|(?<![\w:/])/)[^\s""'`<>|*?]+?\.md\b", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownPath();
}
