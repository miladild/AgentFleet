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
        if (needsMarker && !text.Contains(ContextSizeChatClient.RemovedMarker))
        {
            text += " " + ContextSizeChatClient.RemovedMarker;
        }
        return text;
    }

    /// <summary>
    /// Merge consecutive collapsed messages into one per run.
    /// A collapsed message is: role Assistant, one TextContent starting with EarlierToolCallPrefix.
    /// Merges into one plain sentence that counts the calls by tool name (see <see cref="EarlierCallsSummary"/>).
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
    /// Builds the one message a run of collapsed groups becomes: a plain sentence that counts the calls by tool name. It has no
    /// call-like syntax and no bracketed header, so a model has nothing to continue as a reply of its own.
    /// </summary>
    private static ChatMessage CreateMergedMessage(List<ChatMessage> collapsed)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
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
                    counts[name.Groups[1].Value] = counts.GetValueOrDefault(name.Groups[1].Value) + 1;
                }
            }
        }

        string list = counts.Count == 0
            ? "several tools"
            : string.Join(", ", counts.Select(call => call.Value == 1 ? call.Key : $"{call.Key} x{call.Value}"));
        return new ChatMessage(ChatRole.Assistant, $"{EarlierCallsSummary}{list}. Their details were left out to save room.");
    }

    /// <summary>The start of the summary sentence that stands in for a run of collapsed tool calls.</summary>
    internal const string EarlierCallsSummary = "Earlier in this step you already called: ";

    [GeneratedRegex(@"^([A-Za-z_][\w.-]*)\(")]
    private static partial Regex CallName();
}
