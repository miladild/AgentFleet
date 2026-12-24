using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentFleet;

/// <summary>
/// Tells a Strata or Junie Local server which part of a prompt the next request will start with. The fleet ends a request with a note about the files
/// and the latest checks (<see cref="ContextInjection.ApplyTail"/>) that the next request no longer has at that place. Such an
/// engine keeps what it has read only up to the last message, so with such a note it read the whole conversation again on every request.
/// The field "strata_prefix", which both understand, makes it keep the messages before the note. What the model reads stays the same.
/// The messages are counted in the request as it is sent, because one message of the fleet can become several there.
/// </summary>
/// <param name="inner">The handler the request goes on to.</param>
internal sealed class LastingPrefixHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request is { Method.Method: "POST", Content: { } content } &&
            request.RequestUri?.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) == true &&
            WithPrefix(await content.ReadAsStringAsync(cancellationToken)) is { } marked)
        {
            request.Content = new StringContent(marked, Encoding.UTF8, "application/json");
        }

        return await base.SendAsync(request, cancellationToken);
    }

    /// <summary>The request body with the lasting part marked, or null when the request does not end with the fleet's note.</summary>
    /// <param name="body">The JSON body of a chat request.</param>
    internal static string? WithPrefix(string body)
    {
        // Most requests carry no note, and a body without its first line needs no reading.
        if (!body.Contains(ContextInjection.TailHeader, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(body) is not JsonObject root || root.ContainsKey("strata_prefix") ||
                root["messages"] is not JsonArray { Count: > 1 } messages || !IsNote(messages[^1]))
            {
                return null;
            }

            root["strata_prefix"] = new JsonObject { ["messages"] = messages.Count - 1 };
            return root.ToJsonString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The text of a message is a string, or a list of parts whose first one is the text.
    private static bool IsNote(JsonNode? message)
    {
        if (message is not JsonObject fields || Text(fields["role"]) != "user")
        {
            return false;
        }

        string? text = fields["content"] is JsonArray { Count: > 0 } parts ? Text((parts[0] as JsonObject)?["text"]) : Text(fields["content"]);
        return text?.StartsWith(ContextInjection.TailHeader, StringComparison.Ordinal) == true;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
