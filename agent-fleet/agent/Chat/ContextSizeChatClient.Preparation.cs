using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaChatRequest = OllamaSharp.Models.Chat.ChatRequest;

namespace AgentFleet;

/// <summary>
/// Preparing a request: fitting the conversation into the window, shortening it when it is too long, and estimating its size.
/// </summary>
internal sealed partial class ContextSizeChatClient
{
    private async Task<Sized> PrepareAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        ChatOptions sized = CopyOptionsForSizing(options);
        sized.AdditionalProperties ??= [];

        // num_gpu is the number of the model's layers Ollama puts on the graphics card: 0 keeps the whole model on the processor. Set on
        // every request of a model that runs beside an engine needing the card to itself, whatever the caller asked for.
        if (processorOnly)
        {
            sized.AdditionalProperties["num_gpu"] = 0;
        }

        if (sized.AdditionalProperties.ContainsKey("num_ctx"))
        {
            return new Sized(sized, 0, 0, Chosen: false, messages);
        }

        int ceiling = Math.Min(maximum, await ModelMaximumAsync(cancellationToken) ?? int.MaxValue);
        double scale = Scale;
        int estimate = EstimateTokens(messages, options);
        bool shortened = false;
        // The room kept for the answer: a request that asks for a longer one than usual gets room for it.
        int reserve = Math.Max(MaxAnswerTokens, Math.Min(sized.MaxOutputTokens ?? 0, ceiling / 2));
        if (estimate * scale + reserve > ceiling)
        {
            IReadOnlyList<ChatMessage> fitted = await _fitter.FitAsync(messages, options, ceiling - reserve, scale, cancellationToken);
            if (!ReferenceEquals(fitted, messages))
            {
                int before = estimate;
                messages = fitted;
                shortened = true;
                estimate = EstimateTokens(messages, options);
                LogShortened(ceiling, (int)(before * scale), (int)(estimate * scale));
            }
        }

        int needed = (int)Math.Min(int.MaxValue - 8192, estimate * scale) + reserve;
        int size = ChooseWindowSize(needed, ceiling);
        WarnIfNeedExceedsCeiling(needed, ceiling);
        sized.AdditionalProperties["num_ctx"] = size;

        // Ollama's native API writes until the window is full unless told otherwise, so a model stuck repeating itself
        // could hold a machine past the network timeout (measured: a worker ran for over five minutes on one call). 4096
        // tokens is room for a file of a few hundred lines in one write_file call; bigger files are what edit_file is for.
        sized.MaxOutputTokens ??= Math.Min(MaxAnswerTokens, size / 2);
        return new Sized(sized, estimate, size, Chosen: true, messages, FollowedShortening: shortened, Ceiling: ceiling);
    }

    // Ollama's think: false is set here, unless the caller set its own. A model that thinks first spends its answer
    // budget on it (see FleetNodeConfig.Thinking); a model that cannot think ignores it.
    private ChatOptions CopyOptionsForSizing(ChatOptions? options)
    {
        ChatOptions sized = options?.Clone() ?? new ChatOptions();
        if (thinkingOff && sized.RawRepresentationFactory is null)
        {
            sized.RawRepresentationFactory = _ => new OllamaChatRequest { Think = false };
        }

        return sized;
    }

    /// <summary>The smallest window that holds the request, kept at least for a while (and for the whole round of a plan step) so that a conversation does not shrink and grow again. Never above the ceiling.</summary>
    private int ChooseWindowSize(int needed, int ceiling)
    {
        lock (_gate)
        {
            int size = Sizes.FirstOrDefault(candidate => candidate >= needed, Sizes[^1]);
            if (_keptUntil > DateTimeOffset.UtcNow)
            {
                size = Math.Max(size, _kept);
            }

            // Every call of a plan step asks for the whole window the node is set up with, from the first call: a changed num_ctx makes
            // the server reload the model, and everything it had read of the prompt is read again, so a window that starts small and
            // grows costs a cold read at each size. The ceiling below still caps it at what the node and the model allow.
            if (RunnerCallContext.CurrentTelemetry?.Round is not null)
            {
                size = ceiling;
            }

            size = Math.Min(size, ceiling);
            _kept = size;
            _keptUntil = DateTimeOffset.UtcNow + KeepSize;
            return size;
        }
    }

    private void LogShortened(int ceiling, int before, int after)
    {
        string policy = _fitter.Name == "classic" ? "" : $" using {_fitter.Name}";
        logger.LogInformation(
            "A conversation with {Model} outgrew its {Ceiling}-token window: left out its oldest tool calls and shortened old output, from about {Before} to {After} tokens, keeping the task and the latest turns.{Policy}",
            model, ceiling, before, after, policy);
    }

    private void WarnIfNeedExceedsCeiling(int needed, int ceiling)
    {
        if (needed > ceiling)
        {
            logger.LogWarning(
                "A request to {Model} needs about {Needed} tokens by estimate but the most it may use is {Ceiling}: if the server refuses it, " +
                "it is shortened further. Give this machine a larger contextLength (if its memory allows) or a model with a longer window.",
                model, needed, ceiling);
        }
    }

    // The request is sent from here so that a failure can be reported with what it looked like. A failure is logged once,
    // then rethrown as it was. A success is logged only when the request followed a shortening: the first request after the
    // start of the conversation changed is the one the logs have to show.
    private async Task<ChatResponse> AskAsync(Sized sized, CancellationToken cancellationToken)
    {
        Attempt attempt = StartAttempt(sized);
        SetTelemetryTags(attempt);
        ChatResponse response;
        try
        {
            response = await base.GetResponseAsync(sized.Messages, sized.Options, cancellationToken);
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            Activity.Current?.SetTag("fleet.http_status", StatusOf(exception));
            Activity.Current?.SetStatus(ActivityStatusCode.Error);
            ReportFailure(attempt, exception);
            throw;
        }

        ReportSuccess(attempt);
        return response;
    }

    private void SetTelemetryTags(Attempt attempt)
    {
        Activity? activity = Activity.Current;
        if (activity is null) return;
        activity.SetTag("fleet.node", nodeName);
        activity.SetTag("fleet.model", model);
        activity.SetTag("fleet.num_ctx", attempt.Prepared.Size);
        activity.SetTag("fleet.followed_trim", attempt.Prepared.FollowedShortening);
        activity.SetTag("fleet.prompt_tokens_estimate", attempt.Prepared.Estimate);
        if (RunnerCallContext.TryTelemetryTier(attempt.Prepared.Options, out object? tier))
            activity.SetTag("fleet.tier", tier?.ToString());
        if (RunnerCallContext.TryTelemetryRole(attempt.Prepared.Options, out object? role))
            activity.SetTag("fleet.role", role?.ToString());
    }

    // The HTTP status when the failure carries one, directly or inside another exception.
    private static string StatusOf(Exception exception)
    {
        HttpRequestException? http = (exception as HttpRequestException) ?? (exception.InnerException as HttpRequestException);
        return http?.StatusCode is { } status ? $"{(int)status}" : "none";
    }

    // Diagnostics only: a hash of what a message says, so that requests can be compared without keeping them.
    private static int Fingerprint(ChatMessage message)
    {
        var hash = new HashCode();
        hash.Add(message.Role);
        foreach (AIContent content in message.Contents)
        {
            switch (content)
            {
                case TextContent text:
                    hash.Add(text.Text);
                    break;
                case FunctionCallContent call:
                    hash.Add(call.CallId);
                    hash.Add(call.Name);
                    hash.Add(JsonSerializer.Serialize(call.Arguments));
                    break;
                case FunctionResultContent result:
                    hash.Add(result.CallId);
                    hash.Add(result.Result?.ToString());
                    break;
                default:
                    hash.Add(content.GetType());
                    break;
            }
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// Estimates a request's size in tokens from its characters: messages, tool calls and results, the instructions and the tool
    /// list. An image counts as a fixed budget. Erring high only costs a little memory.
    /// </summary>
    internal static int EstimateTokens(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        long characters = options?.Instructions?.Length ?? 0;
        foreach (ChatMessage message in messages)
        {
            foreach (AIContent content in message.Contents)
            {
                characters += content switch
                {
                    TextContent text => text.Text?.Length ?? 0,
                    FunctionCallContent call => call.Name.Length + (call.Arguments is null ? 0 : JsonSerializer.Serialize(call.Arguments).Length),
                    FunctionResultContent result => result.Result?.ToString()?.Length ?? 0,
                    DataContent => 1500, // An image costs the vision model a fixed budget of tokens, not its byte size.
                    _ => 0
                };
            }
        }

        foreach (AITool tool in options?.Tools ?? [])
        {
            characters += tool.Name.Length + (tool.Description?.Length ?? 0) +
                          (tool is AIFunctionDeclaration declaration ? declaration.JsonSchema.GetRawText().Length : 0);
        }

        return (int)Math.Min(int.MaxValue, characters / CharactersPerToken);
    }

    private async Task<int?> ModelMaximumAsync(CancellationToken cancellationToken)
    {
        if (_looked)
        {
            return _modelMaximum;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using HttpResponseMessage response = await http.PostAsJsonAsync("api/show", new { model }, timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                using JsonDocument show = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                _modelMaximum = MaxContext(show.RootElement);
                _looked = true;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            // Unknown for now: look again on the next request.
        }

        return _modelMaximum;
    }

    /// <summary>
    /// The model's context length from its api/show reply: model_info carries "architecture.context_length", and a model with a
    /// scaled window reports the scaled one there. Null when the reply has none.
    /// </summary>
    internal static int? MaxContext(JsonElement show)
    {
        if (!show.TryGetProperty("model_info", out JsonElement info) || info.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (JsonProperty property in info.EnumerateObject())
        {
            if (property.Name.EndsWith(".context_length", StringComparison.Ordinal) &&
                !property.Name.Contains("original", StringComparison.Ordinal) &&
                property.Value.TryGetInt32(out int value) && value > 0)
            {
                return value;
            }
        }

        return null;
    }
}
