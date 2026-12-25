using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Runs the graphics-card guard before a request that makes an Ollama load a model. A one-model engine (Strata, Junie Local, Magnitude) on
/// the same computer, one that the fleet uses or that runs unlisted on the backend's own computer, is asked to unload first. If it cannot,
/// while a model lab job has the card, or when the card of the backend's own computer has too little room for a model that is not loaded
/// yet, the request is not sent and is answered with 409 and the reason, in Ollama's own error form. A request that unloads a model, or
/// that keeps the model on the processor, does not need the card and passes, and so does every other request.
/// </summary>
/// <param name="guard">The guard that clears the card.</param>
/// <param name="logger">Where a refusal is logged.</param>
internal sealed class OllamaCardGuardHandler(GraphicsCardGuard guard, ILogger logger) : DelegatingHandler
{
    /// <summary>Creates the handler in front of another one, for a client that is built by hand.</summary>
    /// <param name="guard">The guard that clears the card.</param>
    /// <param name="logger">Where a refusal is logged.</param>
    /// <param name="inner">The handler the request goes on to.</param>
    public OllamaCardGuardHandler(GraphicsCardGuard guard, ILogger logger, HttpMessageHandler inner)
        : this(guard, logger)
    {
        InnerHandler = inner;
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri is not { } address || !RunsModel(address))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        (bool needsCard, string? model) = await ReadBodyAsync(request, cancellationToken);
        if (!needsCard)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        // Held until the answer starts: by then the model is loaded and the engine's own check sees it.
        using CardLease lease = await guard.ForOllamaAsync(address, cancellationToken, model);
        if (!lease.Verdict.Clear)
        {
            // A lab job that has the card is no fault, and it can last for hours.
            logger.Log(lease.Verdict.HeldByLabJob ? LogLevel.Information : LogLevel.Error, "Not sending the request to Ollama: {Reason}", lease.Verdict.Reason);
            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                RequestMessage = request,
                // Ollama's client shows only this line of a refusal, not the body.
                ReasonPhrase = lease.Verdict.Reason?.ReplaceLineEndings(" "),
                Content = JsonContent.Create(new { error = lease.Verdict.Reason })
            };
        }

        return await base.SendAsync(request, cancellationToken);
    }

    // Ollama's calls that load a model: its own API, and the OpenAI-compatible one on Ollama's port.
    private static bool RunsModel(Uri address) => address.AbsolutePath switch
    {
        "/api/chat" or "/api/generate" or "/api/embed" or "/api/embeddings" => true,
        "/v1/chat/completions" => address.Port == NodeApi.OllamaPort,
        _ => false
    };

    // Whether the request needs the card, and the model it names. It does not for an unload (keep_alive 0 and nothing to answer) and for a
    // model kept off the card (num_gpu 0). A body that cannot be read counts as one that needs the card.
    private static async Task<(bool NeedsCard, string? Model)> ReadBodyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is null)
        {
            return (true, null);
        }

        try
        {
            await request.Content.LoadIntoBufferAsync(cancellationToken);
            using JsonDocument document = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            JsonElement body = document.RootElement;
            if (body.ValueKind != JsonValueKind.Object)
            {
                return (true, null);
            }

            bool unloads = IsZero(body, "keep_alive") && !body.TryGetProperty("messages", out _) && !body.TryGetProperty("prompt", out _);
            bool onProcessor = body.TryGetProperty("options", out JsonElement options) && options.ValueKind == JsonValueKind.Object && IsZero(options, "num_gpu");
            string? model = body.TryGetProperty("model", out JsonElement name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            return (!unloads && !onProcessor, model);
        }
        catch (JsonException)
        {
            return (true, null);
        }
    }

    private static bool IsZero(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && number == 0;
}
