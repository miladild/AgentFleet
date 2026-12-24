#pragma warning disable MAAI001

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The text a collapsed tool-call group becomes (one short line per call), and the merge of consecutive collapsed
/// messages into one message, used by the maf-collapse fitting policy.
/// </summary>
internal static partial class CollapsedToolCalls
{
    private const string EarlierToolCallPrefix = "[earlier tool call] ";

    /// <summary>How many files the summary names for one tool.</summary>
    private const int MaxNamedFiles = 5;

    /// <summary>
    /// Format a collapsed tool call group as a single line with minimal detail.
    /// Each tool call is paired with its result: "name(args) -> result".
    /// Whitespace is flattened to single spaces before length cuts.
    /// Arguments are cut at 160 chars with "...", results at 200 chars.
    /// RemovedMarker is added at most once per group.
    /// Unpaired results are shown on their own.
    /// </summary>
    public static string Format(CompactionMessageGroup group)
    {
        Dictionary<string, string> results = CollectResults(group, out bool needsMarker);
        var lines = new List<string>();

        // Pair calls with results
        foreach (ChatMessage message in group.Messages)
        {
            foreach (var content in message.Contents.OfType<FunctionCallContent>())
            {
                lines.Add(FormatCall(content, results));
            }
        }

        AddUnpairedResults(group, results, lines);

        string text = EarlierToolCallPrefix + string.Join("; ", lines);
        if (needsMarker && !text.Contains(ContextLimits.RemovedMarker))
        {
            text += " " + ContextLimits.RemovedMarker;
        }
        return text;
    }

    /// <summary>
    /// Merge consecutive collapsed messages into one per run.
    /// A collapsed message is: role Assistant, one TextContent starting with EarlierToolCallPrefix.
    /// Merges into one plain sentence that counts the calls by tool name and names their newest files (see <see cref="ContextLimits.EarlierCallsSummary"/>).
    /// </summary>
    public static List<ChatMessage> Merge(IEnumerable<ChatMessage> messages)
    {
        var result = new List<ChatMessage>();
        var collapsedRun = new List<ChatMessage>();

        foreach (var msg in messages)
        {
            if (IsCollapsed(msg))
            {
                collapsedRun.Add(msg);
            }
            else
            {
                // End of run - merge if there were any
                if (collapsedRun.Count > 0)
                {
                    result.Add(CreateMergedMessage(collapsedRun));
                    collapsedRun.Clear();
                }
                result.Add(msg);
            }
        }

        // Handle final run
        if (collapsedRun.Count > 0)
        {
            result.Add(CreateMergedMessage(collapsedRun));
        }

        return result;
    }

    /// <summary>Map each result's call ID to its flattened, cut text. Sets <paramref name="needsMarker"/> when one was cut.</summary>
    private static Dictionary<string, string> CollectResults(CompactionMessageGroup group, out bool needsMarker)
    {
        needsMarker = false;
        // Build a map of call IDs to their results for pairing
        var results = new Dictionary<string, string>();
        foreach (ChatMessage message in group.Messages)
        {
            foreach (var content in message.Contents.OfType<FunctionResultContent>())
            {
                string resultText = content.Result?.ToString() ?? "";
                // Flatten whitespace before applying length cut
                resultText = FlattenWhitespace(resultText);
                if (resultText.Length > 200)
                {
                    resultText = resultText[..200];
                    needsMarker = true;
                }
                results[content.CallId] = resultText;
            }
        }

        return results;
    }

    /// <summary>One call as "name(args)", with its result after " -> " when one was paired.</summary>
    private static string FormatCall(FunctionCallContent content, Dictionary<string, string> results)
    {
        string args = content.Arguments is not null
            ? JsonSerializer.Serialize(content.Arguments)
            : "";
        // Flatten whitespace before applying length cut
        args = FlattenWhitespace(args);

        if (args.Length > 160)
        {
            args = args[..160] + "...";
        }

        if (results.TryGetValue(content.CallId, out string? resultText))
        {
            return $"{content.Name}({args}) -> {resultText}";
        }

        return $"{content.Name}({args})";
    }

    /// <summary>Add the results whose call is not in the group, each on its own line.</summary>
    private static void AddUnpairedResults(CompactionMessageGroup group, Dictionary<string, string> results, List<string> lines)
    {
        var pairedIds = group.Messages
            .SelectMany(m => m.Contents.OfType<FunctionCallContent>())
            .Select(c => c.CallId)
            .ToHashSet();

        foreach (var result in results)
        {
            if (!pairedIds.Contains(result.Key))
            {
                lines.Add("-> " + result.Value);
            }
        }
    }

    /// <summary>
    /// Flatten every run of whitespace (spaces, tabs, CR, LF) to a single space. A "; " inside the text becomes ", " so that the
    /// "; " between two calls is the only one left and the merge can tell the calls apart from code inside a result.
    /// </summary>
    private static string FlattenWhitespace(string text) => Regex.Replace(text, @"\s+", " ").Replace("; ", ", ", StringComparison.Ordinal);

    private static bool IsCollapsed(ChatMessage msg) =>
        msg.Role == ChatRole.Assistant &&
        msg.Contents.Count == 1 &&
        msg.Contents[0] is TextContent textContent &&
        textContent.Text.StartsWith(EarlierToolCallPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Builds the one message a run of collapsed groups becomes: a plain sentence that counts the calls by tool name and names
    /// the newest files of each, so the model knows what it has read. It has no call-like syntax and no bracketed header, so a
    /// model has nothing to continue as a reply of its own.
    /// </summary>
    private static ChatMessage CreateMergedMessage(List<ChatMessage> collapsed)
    {
        var calls = new List<(string Name, string? File)>();
        foreach (var msg in collapsed)
        {
            string text = ((TextContent)msg.Contents[0]).Text;
            string withoutPrefix = text.StartsWith(EarlierToolCallPrefix, StringComparison.Ordinal)
                ? text[EarlierToolCallPrefix.Length..]
                : text;

            foreach (string segment in withoutPrefix.Split("; "))
            {
                Match name = CallName().Match(segment);
                if (name.Success)
                {
                    calls.Add((name.Groups[1].Value, FileOf(segment)));
                }
            }
        }

        string list = calls.Count == 0
            ? "several tools"
            : string.Join("; ", calls.GroupBy(call => call.Name, call => call.File).Select(tool => DescribeCalls(tool.Key, [.. tool])));
        return new ChatMessage(ChatRole.Assistant, $"{ContextLimits.EarlierCallsSummary}{list}. Their details were left out to save room.");
    }

    /// <summary>One tool's calls, such as "read_file x3 on b.ts, a.ts": the newest file first, each file once.</summary>
    private static string DescribeCalls(string name, List<string?> filePerCall)
    {
        string calls = filePerCall.Count == 1 ? name : $"{name} x{filePerCall.Count}";
        List<string> files = [.. filePerCall.OfType<string>().Reverse().Distinct(StringComparer.Ordinal)];
        if (files.Count == 0)
        {
            return calls;
        }

        string more = files.Count > MaxNamedFiles ? $" and {files.Count - MaxNamedFiles} more" : "";
        return $"{calls} on {string.Join(", ", files.Take(MaxNamedFiles))}{more}";
    }

    /// <summary>The path a formatted call was given, or null when it has none or its arguments were cut before the path ended.</summary>
    private static string? FileOf(string call)
    {
        // Only the arguments are searched: a result can hold a path of its own.
        string arguments = call.Split(") -> ", 2)[0];
        Match path = PathArgument().Match(arguments);
        return path.Success ? FlattenWhitespace(JsonSerializer.Deserialize<string>(path.Groups[1].Value)!) : null;
    }

    [GeneratedRegex(@"^([A-Za-z_][\w.-]*)\(")]
    private static partial Regex CallName();

    [GeneratedRegex("""
        "path":("(?:[^"\\]|\\.)*")
        """)]
    private static partial Regex PathArgument();
}
