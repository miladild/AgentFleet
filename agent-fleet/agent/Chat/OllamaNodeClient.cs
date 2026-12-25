using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

namespace AgentFleet;

/// <summary>
/// Everything needed to reach one Ollama node and talk to its model. The test handler, the context fitter and the retry policy are
/// optional; without a retry policy a Junie Local or Strata node gets its own (see OllamaNodeClient.RetryPolicyFor) and every other node the SDK's.
/// The card guard keeps an Ollama model off the graphics card a one-model engine is about to use: for such an engine it clears the
/// Ollama beside it before each chat request; for an Ollama beside a Strata server it has Strata unload first; for a model with ProcessorOnly (on Ollama's own API) it checks after each answer that
/// the model did stay off the card. ContextIsSet says that ContextLength comes from the machine's own settings and is not the fleet's
/// default: a server that sizes its own context then gets long conversations shortened to it.
/// </summary>
internal sealed record OllamaNodeConnection(
    Uri OpenAiEndpoint,
    string Model,
    string? Api,
    int ContextLength,
    TimeSpan NetworkTimeout,
    string Thinking = NodeThinking.Off,
    HttpMessageHandler? Handler = null,
    IContextWindowFitter? Fitter = null,
    string? NodeName = null,
    ClientRetryPolicy? RetryPolicy = null,
    GraphicsCardGuard? CardGuard = null,
    bool ProcessorOnly = false,
    bool ContextIsSet = false);

/// <summary>
/// Builds the chat client for a node. A node whose api is "openai", "magnitude", "junie" or "strata" is reached through the OpenAI-compatible
/// API; any other node is reached through Ollama's native API, with the error-body, no-truncation and context-size layers in front
/// of it.
/// </summary>
internal static class OllamaNodeClient
{
    /// <summary>The most tokens one answer of an OpenAI-style server may use: twice an Ollama's, enough to write a file of about 800 lines.</summary>
    internal const int MostAnswerTokens = 8192;

    /// <summary>
    /// The most a machine is asked for when it does not set its own contextLength. Each request asks only for what it
    /// needs (see ContextSizeChatClient); this is the ceiling, for a long plan step reading several files.
    /// </summary>
    public const int DefaultContextLength = 32768;

    /// <summary>The routing model reads one short prompt: a large window would only take graphics memory from the others.</summary>
    public const int TriageContextLength = 8192;

    /// <summary>The context length from an environment value, or the default when the value is missing or outside 2048 to 1048576.</summary>
    public static int ConfiguredDefault(string? environmentValue) =>
        int.TryParse(environmentValue, out int value) && value is >= 2048 and <= 1_048_576 ? value : DefaultContextLength;

    // A Magnitude or Junie Local server's model list, read with the node's own connection settings and key, to find the id a request must name.
    private static async Task<IReadOnlyList<EngineModels.Entry>> ReadEngineModelsAsync(OllamaNodeConnection connection, Uri endpoint,
        CancellationToken cancellationToken)
    {
        using var http = new HttpClient(connection.Handler ?? MachineConnector.Shared.CreateHandler(), disposeHandler: connection.Handler is null)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
        using var request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/models")), connection.Api);
        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return EngineModels.Parse(await response.Content.ReadFromJsonAsync<EngineModels.ModelsReply>(cancellationToken));
    }

    /// <summary>
    /// The retry rules of a node's kind: those of Junie Local and Strata wait for the model to load instead of giving up after a few
    /// seconds; null for every other kind, which keeps the SDK's own.
    /// </summary>
    /// <param name="api">The node's api setting.</param>
    /// <param name="logger">Where the policy logs each new try.</param>
    internal static ClientRetryPolicy? RetryPolicyFor(string? api, ILogger logger) =>
        NodeApi.ReportsActivity(api) ? new JunieRetryPolicy(logger, engine: NodeApi.LabelOf(api)) : null;

    // The OpenAI client wants a key even when the server ignores it. A server that asks for its own (Magnitude, Junie Local) gets the
    // real one from NodeKeyHandler, read when each request is sent, so no copy of it is kept here.
    private const string PlaceholderKey = "ollama";

    /// <summary>
    /// Creates the chat client for a node. Telemetry tags are added only when telemetry is on. Every client is wrapped in the
    /// tool-call rescue, which repairs a tool call the model wrote as plain text.
    /// </summary>
    public static IChatClient Create(OllamaNodeConnection connection, ILogger logger)
    {
        Uri endpoint = connection.OpenAiEndpoint;
        IChatClient raw;
        if (NodeApi.SpeaksOpenAi(connection.Api))
        {
            HttpMessageHandler handler = connection.Handler ?? MachineConnector.Shared.CreateHandler();
            if (NodeApi.TakesKey(connection.Api))
            {
                handler = new NodeKeyHandler(connection.Api, handler);
            }

            // The fleet's closing note changes with every request; an engine that can keep what comes before it is told to.
            if (NodeApi.KeepsMarkedPrefix(connection.Api))
            {
                handler = new LastingPrefixHandler(handler);
            }

            // Two models of different servers must not hold the graphics card together: before the chat request that makes a one-model
            // engine load its model, the guard unloads what the other servers beside it hold, or the request is turned away with the reason.
            if (NodeApi.HoldsOneModel(connection.Api) && connection.CardGuard is { } cardGuard)
            {
                handler = new GraphicsCardGuardHandler(cardGuard, handler, logger);
            }
            else if (connection.CardGuard is { } ollamaGuard)
            {
                // The server may be an Ollama reached through its OpenAI-compatible API; the handler lets everything else pass.
                handler = new OllamaCardGuardHandler(ollamaGuard, logger, handler);
            }

            var options = new OpenAIClientOptions
            {
                Endpoint = endpoint,
                NetworkTimeout = connection.NetworkTimeout,
                Transport = new HttpClientPipelineTransport(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
            };

            // Only a Junie Local or Strata node gets its own retry rules; every other server keeps the SDK's default.
            ClientRetryPolicy? retryPolicy = connection.RetryPolicy ?? RetryPolicyFor(connection.Api, logger);
            if (retryPolicy is not null)
            {
                options.RetryPolicy = retryPolicy;
            }

            var client = new OpenAIClient(new ApiKeyCredential(PlaceholderKey), options);
            bool holdsOneModel = NodeApi.HoldsOneModel(connection.Api);
            raw = holdsOneModel
                ? new EngineModelClient(connection.Model, model => client.GetChatClient(model).AsIChatClient(),
                    token => ReadEngineModelsAsync(connection, endpoint, token))
                : client.GetChatClient(connection.Model).AsIChatClient();
            if (holdsOneModel && NodeThinking.Normalize(connection.Thinking) == NodeThinking.Off)
            {
                raw = new ReasoningOffChatClient(raw, templateSwitch: NodeApi.IsStrata(connection.Api));
            }

            // Junie Local and Strata report token counts only. This client adds the times and the cache hits to the log line of a plan round.
            if (NodeApi.ReportsActivity(connection.Api))
            {
                raw = new EngineCallTimingChatClient(raw);
            }

            // Strata refuses a conversation longer than its context instead of cutting it. The other servers choose their own context, so a
            // conversation is shortened for them only when the machine's settings name it. Outside the timing, so that a round's log
            // line describes what was sent.
            if (NodeApi.IsStrata(connection.Api) || connection.ContextIsSet)
            {
                raw = new EngineContextFitChatClient(raw, connection.Fitter ?? ClassicContextWindowFitter.Instance, connection.ContextLength,
                    connection.Model, logger);
            }

            // A limit, so that a model stuck repeating itself does not hold the machine until the network timeout. A caller's own is kept.
            int answerLimit = Math.Min(MostAnswerTokens, connection.ContextLength / 2);
            raw = raw.AsBuilder().ConfigureOptions(options => options.MaxOutputTokens ??= answerLimit).Build();
        }
        else
        {
            var root = new UriBuilder(endpoint.Scheme, endpoint.Host, endpoint.IsDefaultPort ? -1 : endpoint.Port, "/").Uri;
            HttpMessageHandler handler = connection.Handler ?? MachineConnector.Shared.CreateHandler();

            // Before this Ollama loads a model, a Strata server on the same computer gives the graphics card back. A model kept on the
            // processor does not need the card.
            if (connection.CardGuard is { } cardGuard && !connection.ProcessorOnly)
            {
                handler = new OllamaCardGuardHandler(cardGuard, logger, handler);
            }

            var http = new HttpClient(new OllamaErrorBodyHandler(new OllamaNoTruncationHandler(handler), logger, connection.Model))
            {
                BaseAddress = root,
                Timeout = connection.NetworkTimeout
            };
            var settings = new ContextSizeSettings(connection.Model, connection.ContextLength,
                ThinkingOff: NodeThinking.Normalize(connection.Thinking) == NodeThinking.Off, Fitter: connection.Fitter, NodeName: connection.NodeName,
                ProcessorOnly: connection.ProcessorOnly);
            raw = new ContextSizeChatClient(new OllamaApiClient(http, connection.Model), http, logger, settings);
        }

        // Only with telemetry on: the Ollama client already tags its own spans, and off must leave the graph unchanged.
        if (FleetTelemetry.Enabled && raw is not ContextSizeChatClient)
            raw = new NodeTelemetryChatClient(raw, connection.NodeName, connection.Model);

        // A model asked to stay on the processor beside an engine that needs the card: after each answer, check that it did.
        if (connection.ProcessorOnly && !NodeApi.SpeaksOpenAi(connection.Api) && connection.CardGuard is { } processorGuard)
        {
            raw = new ProcessorOnlyChatClient(raw, connection.Model, processorGuard, OllamaAddress.RootOf(endpoint), logger);
        }

        // Works around an Ollama bug (ollama/ollama#18530, #18563) where its qwen3-coder tool-call parser can
        // silently fail to structure a tool call, leaking it as plain <function=...> text instead. No-op otherwise.
        // Each request is counted while it is open, so the engine is not turned off under it after a switch (see EngineTurnOff).
        return new EngineRequestCountingChatClient(new ToolCallRescueChatClient(raw, logger), EngineRequests.Shared, endpoint);
    }
}
