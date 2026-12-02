using System.ClientModel;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

namespace AgentFleet;

/// <summary>Everything needed to reach one Ollama node and talk to its model. The test handler and the context fitter are optional.</summary>
internal sealed record OllamaNodeConnection(
    Uri OpenAiEndpoint,
    string Model,
    string? Api,
    int ContextLength,
    TimeSpan NetworkTimeout,
    string Thinking = NodeThinking.Off,
    HttpMessageHandler? Handler = null,
    IContextWindowFitter? Fitter = null,
    string? NodeName = null);

internal static class OllamaNodeClient
{
    /// <summary>
    /// The most a machine is asked for when it does not set its own contextLength. Each request asks only for what it
    /// needs (see ContextSizeChatClient); this is the ceiling, for a long plan step reading several files.
    /// </summary>
    public const int DefaultContextLength = 32768;

    /// <summary>The routing model reads one short prompt: a large window would only take graphics memory from the others.</summary>
    public const int TriageContextLength = 8192;

    public static int ConfiguredDefault(string? environmentValue) =>
        int.TryParse(environmentValue, out int value) && value is >= 2048 and <= 1_048_576 ? value : DefaultContextLength;

    public static IChatClient Create(OllamaNodeConnection connection, ILogger logger)
    {
        Uri endpoint = connection.OpenAiEndpoint;
        IChatClient raw;
        if (string.Equals(connection.Api, "openai", StringComparison.OrdinalIgnoreCase))
        {
            var client = new OpenAIClient(
                new ApiKeyCredential("ollama"), // Servers that ignore the key still need one.
                new OpenAIClientOptions { Endpoint = endpoint, NetworkTimeout = connection.NetworkTimeout });
            raw = client.GetChatClient(connection.Model).AsIChatClient();
        }
        else
        {
            var root = new UriBuilder(endpoint.Scheme, endpoint.Host, endpoint.IsDefaultPort ? -1 : endpoint.Port, "/").Uri;
            var http = new HttpClient(new OllamaErrorBodyHandler(new OllamaNoTruncationHandler(connection.Handler ?? new HttpClientHandler()), logger, connection.Model))
            {
                BaseAddress = root,
                Timeout = connection.NetworkTimeout
            };
            var settings = new ContextSizeSettings(connection.Model, connection.ContextLength,
                ThinkingOff: NodeThinking.Normalize(connection.Thinking) == NodeThinking.Off, Fitter: connection.Fitter, NodeName: connection.NodeName);
            raw = new ContextSizeChatClient(new OllamaApiClient(http, connection.Model), http, logger, settings);
        }

        // Only with telemetry on: the Ollama client already tags its own spans, and off must leave the graph unchanged.
        if (FleetTelemetry.Enabled && raw is not ContextSizeChatClient)
            raw = new NodeTelemetryChatClient(raw, connection.NodeName, connection.Model);

        // Works around a known, open Ollama bug (ollama/ollama#18530, #18563) where its qwen3-coder tool-call parser can
        // silently fail to structure a tool call, leaking it as plain <function=...> text instead. No-op otherwise.
        return new ToolCallRescueChatClient(raw, logger);
    }
}
