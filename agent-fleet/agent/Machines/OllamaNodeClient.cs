using System.ClientModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OllamaSharp;
using OllamaChatRequest = OllamaSharp.Models.Chat.ChatRequest;
using OpenAI;

namespace AgentFleet;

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

    public static IChatClient Create(
        Uri openAiEndpoint,
        string model,
        string? api,
        int contextLength,
        TimeSpan networkTimeout,
        ILogger logger,
        string thinking = NodeThinking.Off,
        HttpMessageHandler? handler = null,
        IContextWindowFitter? fitter = null,
        string? nodeName = null)
    {
        IChatClient raw;
        if (string.Equals(api, "openai", StringComparison.OrdinalIgnoreCase))
        {
            var client = new OpenAIClient(
                new ApiKeyCredential("ollama"), // Servers that ignore the key still need one.
                new OpenAIClientOptions { Endpoint = openAiEndpoint, NetworkTimeout = networkTimeout });
            raw = client.GetChatClient(model).AsIChatClient();
        }
        else
        {
            var root = new UriBuilder(openAiEndpoint.Scheme, openAiEndpoint.Host, openAiEndpoint.IsDefaultPort ? -1 : openAiEndpoint.Port, "/").Uri;
            var http = new HttpClient(new OllamaErrorBodyHandler(new OllamaNoTruncationHandler(handler ?? new HttpClientHandler()), logger, model))
            {
                BaseAddress = root,
                Timeout = networkTimeout
            };
            raw = new ContextSizeChatClient(new OllamaApiClient(http, model), http, model, contextLength, logger,
                thinkingOff: NodeThinking.Normalize(thinking) == NodeThinking.Off, fitter: fitter, nodeName: nodeName);
        }

        // Only with telemetry on: the Ollama client already tags its own spans, and off must leave the graph unchanged.
        if (FleetTelemetry.Enabled && raw is not ContextSizeChatClient)
            raw = new NodeTelemetryChatClient(raw, nodeName, model);

        // Works around a known, open Ollama bug (ollama/ollama#18530, #18563) where its qwen3-coder tool-call parser can
        // silently fail to structure a tool call, leaking it as plain <function=...> text instead. No-op otherwise.
        return new ToolCallRescueChatClient(raw, logger);
    }
}
