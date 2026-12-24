using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Reads the examples of a dataset input: the lines of an uploaded JSONL text and the saved chats picked. The format is the
/// one the training runner validates: one {"messages":[{"role":"system|user|assistant|tool","content":"text"}]} per line,
/// with at least one user and one assistant message.
/// </summary>
internal static class ModelLabDatasetParser
{
    /// <summary>The largest input, in UTF-8 bytes, that the lab reads.</summary>
    public const int MaxInputBytes = 20 * 1024 * 1024;

    /// <summary>The most examples one dataset may hold.</summary>
    public const int MaxExamples = 20000;

    private const int CharactersPerToken = 4;

    private static readonly string[] FileRoles = ["system", "user", "assistant", "tool"];
    private static readonly string[] ChatRoles = ["user", "assistant"];
    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Reads the JSONL text. Blank lines are skipped. Each problem is reported with its line number and the line is left out.
    /// </summary>
    public static (List<DatasetMessage[]> Examples, List<DatasetLineError> Errors) ParseFile(string jsonl)
    {
        var examples = new List<DatasetMessage[]>();
        var errors = new List<DatasetLineError>();
        int lineNumber = 0;
        // The lines are cut out one at a time, so a 20 MB input is not copied into an array of lines first.
        int start = 0;
        while (start <= jsonl.Length)
        {
            int end = jsonl.IndexOf('\n', start);
            if (end < 0)
            {
                end = jsonl.Length;
            }

            lineNumber++;
            string line = jsonl[start..end].TrimEnd('\r');
            start = end + 1;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? problem = TryParseLine(line, out DatasetMessage[] messages);
            if (problem is null)
            {
                examples.Add(messages);
            }
            else
            {
                errors.Add(new DatasetLineError(lineNumber, problem));
            }
        }

        return (examples, errors);
    }

    /// <summary>
    /// A chat as one example: its user and assistant text, in order. Empty text, tool results and reasoning are left out. Null when
    /// the chat has no user or no assistant text.
    /// </summary>
    public static DatasetMessage[]? ChatExample(SessionRecord chat)
    {
        if (chat.Messages.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var messages = new List<DatasetMessage>();
        foreach (JsonElement message in chat.Messages.EnumerateArray())
        {
            if (message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("role", out JsonElement roleElement) ||
                roleElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string role = roleElement.GetString() ?? string.Empty;
            if (Array.IndexOf(ChatRoles, role) < 0)
            {
                continue;
            }

            string text = TextOf(message);
            if (text.Trim().Length > 0)
            {
                messages.Add(new DatasetMessage(role, text));
            }
        }

        return HasBothTurns(messages, ChatRoles) ? [.. messages] : null;
    }

    /// <summary>The line of a JSONL file for one example, in the canonical shape: only the role and the content of each message.</summary>
    public static string ToLine(IEnumerable<DatasetMessage> messages) =>
        JsonSerializer.Serialize(new { messages = messages.Select(message => new { role = message.Role, content = message.Content }) }, WriteOptions);

    /// <summary>
    /// The approximate number of tokens in one saved line: the text of its messages, four characters for one token, rounded up. The
    /// line is one that <see cref="ToLine"/> wrote.
    /// </summary>
    public static int ApproximateTokens(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        int characters = document.RootElement.GetProperty("messages").EnumerateArray()
            .Sum(message => message.GetProperty("content").GetString()?.Length ?? 0);
        return (characters + CharactersPerToken - 1) / CharactersPerToken;
    }

    /// <summary>The number of UTF-8 bytes of a text.</summary>
    public static int ByteCount(string text) => Encoding.UTF8.GetByteCount(text);

    private static string? TryParseLine(string line, out DatasetMessage[] messages)
    {
        messages = [];
        using JsonDocument? document = ParseOrNull(line);
        if (document is null)
        {
            return "The line is not valid JSON.";
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("messages", out JsonElement list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return "Each line needs a messages list.";
        }

        var parsed = new List<DatasetMessage>();
        int position = 0;
        foreach (JsonElement message in list.EnumerateArray())
        {
            position++;
            if (message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("role", out JsonElement roleElement) ||
                roleElement.ValueKind != JsonValueKind.String ||
                Array.IndexOf(FileRoles, roleElement.GetString()) < 0)
            {
                return $"Message {position} needs a role of system, user, assistant or tool.";
            }

            if (!message.TryGetProperty("content", out JsonElement contentElement) || contentElement.ValueKind != JsonValueKind.String)
            {
                return $"Message {position} needs text content.";
            }

            parsed.Add(new DatasetMessage(roleElement.GetString()!, contentElement.GetString()!));
        }

        if (!HasBothTurns(parsed, ["user", "assistant"]))
        {
            return "An example needs at least one user message and one assistant message.";
        }

        messages = [.. parsed];
        return null;
    }

    private static JsonDocument? ParseOrNull(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string TextOf(JsonElement message)
    {
        if (!message.TryGetProperty("content", out JsonElement content))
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

        // Parts of a message: only the text parts count, so reasoning and other parts are left out.
        var parts = new List<string>();
        foreach (JsonElement part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object &&
                part.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.GetString() == "text" &&
                part.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String)
            {
                parts.Add(text.GetString()!);
            }
        }

        return string.Join("\n", parts);
    }

    private static bool HasBothTurns(IEnumerable<DatasetMessage> messages, string[] required)
    {
        var roles = messages.Select(message => message.Role).ToHashSet(StringComparer.Ordinal);
        return required.All(roles.Contains);
    }
}
