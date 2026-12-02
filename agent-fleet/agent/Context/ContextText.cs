using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>Small helpers for reading the journal's JSON payloads.</summary>
internal static class ContextText
{
    /// <summary>Flattens line breaks to spaces, trims the text and cuts it to at most the limit.</summary>
    public static string Clip(string? text, int limit)
    {
        string value = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return TextClip.Cut(value, limit, trimEnd: true);
    }

    /// <summary>Reads a string property from a JSON object, or null when it is missing or not a string.</summary>
    public static string? String(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object &&
        payload.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Reads a true or false property from a JSON object, or null when it is missing or not a boolean.</summary>
    public static bool? Bool(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object &&
        payload.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    /// <summary>The visible text of a message event: content as a string, or the text parts of an array.</summary>
    public static string MessageText(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("message", out JsonElement message) ||
            message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out JsonElement content))
        {
            return string.Empty;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString() ?? string.Empty;
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        foreach (JsonElement part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                text.Append(part.GetString());
            }
            else if (part.ValueKind == JsonValueKind.Object && String(part, "text") is { } partText)
            {
                text.Append(partText);
            }
        }

        return text.ToString();
    }

    /// <summary>The role of a message payload, such as "user" or "assistant", or an empty string when it has none.</summary>
    public static string Role(JsonElement payload) => String(payload, "role") ?? string.Empty;

    /// <summary>Returns the same JSON with any string longer than the limit cut short and marked.</summary>
    public static JsonElement ShortenLongStrings(JsonElement element, int limit = 20000)
    {
        System.Text.Json.Nodes.JsonNode? node = System.Text.Json.Nodes.JsonNode.Parse(element.GetRawText());
        return JsonSerializer.SerializeToElement(Shorten(node, limit));
    }

    private static System.Text.Json.Nodes.JsonNode? Shorten(System.Text.Json.Nodes.JsonNode? node, int limit)
    {
        switch (node)
        {
            // Only a node that was actually replaced is put back: assigning a node to the slot it already sits in
            // throws ("the node already has a parent"), so unchanged arrays such as tool calls and image parts are left as they are.
            case System.Text.Json.Nodes.JsonObject obj:
                foreach (KeyValuePair<string, System.Text.Json.Nodes.JsonNode?> pair in obj.ToList())
                {
                    System.Text.Json.Nodes.JsonNode? shortened = Shorten(pair.Value, limit);
                    if (!ReferenceEquals(shortened, pair.Value))
                    {
                        obj[pair.Key] = shortened;
                    }
                }

                return obj;
            case System.Text.Json.Nodes.JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    System.Text.Json.Nodes.JsonNode? item = array[i];
                    System.Text.Json.Nodes.JsonNode? shortened = Shorten(item, limit);
                    if (!ReferenceEquals(shortened, item))
                    {
                        array[i] = shortened;
                    }
                }

                return array;
            case System.Text.Json.Nodes.JsonValue value when value.TryGetValue(out string? text) && text.Length > limit:
                return System.Text.Json.Nodes.JsonValue.Create($"{text[..200]}...[{text.Length - 200} more characters left out of the record]");
            default:
                return node;
        }
    }

    /// <summary>One line describing an event, for the assembled context and the compaction summary.</summary>
    public static string Describe(FleetContextEvent e) =>
        $"#{e.Id} {e.Kind}{(e.Node is null ? string.Empty : $" [{e.Node}]")}: {Body(e)}";

    /// <summary>What an event says, without its id and kind.</summary>
    public static string Body(FleetContextEvent e)
    {
        JsonElement p = e.Payload;
        return e.Kind switch
        {
            FleetContextEventKind.Message or FleetContextEventKind.MessageUpdated =>
                $"{Role(p)}: {Clip(MessageText(p), 220)}",
            FleetContextEventKind.Decision =>
                Clip(String(p, "text"), 300) + (String(p, "reason") is { Length: > 0 } reason ? $" (why: {Clip(reason, 160)})" : string.Empty),
            FleetContextEventKind.Verification =>
                $"{(Bool(p, "passed") == true ? "PASSED" : "FAILED")} {Clip(String(p, "command"), 120)}" +
                (Bool(p, "passed") == true ? string.Empty : $" - {Clip(String(p, "output"), 240)}"),
            FleetContextEventKind.Error => ErrorBody(p),
            FleetContextEventKind.PlanTransition =>
                $"{Clip(String(p, "to"), 40)} {Clip(String(p, "note"), 200)}",
            FleetContextEventKind.ToolCall =>
                $"{String(p, "name") ?? "tool"} {Clip(ArgumentSummary(p), 140)}",
            FleetContextEventKind.ToolResult =>
                $"{String(p, "name") ?? "tool"} -> {Clip(String(p, "result"), 160)}",
            FleetContextEventKind.ArtifactPublished or FleetContextEventKind.ArtifactDiverged =>
                $"{Clip(String(p, "path"), 200)} sha256 {ShortHash(String(p, "sha256"))}",
            FleetContextEventKind.Route =>
                $"routed to {String(p, "node")} ({Clip(String(p, "reason"), 80)})",
            FleetContextEventKind.AssistantOutput => Clip(String(p, "text"), 200),
            FleetContextEventKind.Feedback => $"the user gave an answer a thumbs {String(p, "rating")}",
            _ => Clip(p.ValueKind == JsonValueKind.Object ? p.GetRawText() : string.Empty, 160)
        };
    }

    private static string ArgumentSummary(JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("arguments", out JsonElement arguments))
        {
            return arguments.ValueKind == JsonValueKind.String ? arguments.GetString() ?? string.Empty : arguments.GetRawText();
        }

        return string.Empty;
    }

    private static string ErrorBody(JsonElement payload)
    {
        string source = String(payload, "source") ?? string.Empty;
        string tool = String(payload, "tool") ?? string.Empty;
        string message = Clip(String(payload, "message"), 220);
        string partial = String(payload, "partialOutput") ?? string.Empty;
        return (source.Length == 0 ? string.Empty : source + (tool.Length == 0 ? ": " : $" [{tool}]: ")) + message +
               (partial.Length == 0 ? string.Empty : " Partial output before failure: " + Clip(partial, 160));
    }

    /// <summary>The first ten characters of a hash for display, or "(none)" when there is no hash.</summary>
    public static string ShortHash(string? hash) => string.IsNullOrEmpty(hash) ? "(none)" : hash[..Math.Min(10, hash.Length)];
}
