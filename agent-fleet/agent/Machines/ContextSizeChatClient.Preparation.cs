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

// Preparing a request: fitting the conversation into the window, shortening it when it is too long, and estimating its size.
internal sealed partial class ContextSizeChatClient
{
    private async Task<Sized> PrepareAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        ChatOptions sized = options?.Clone() ?? new ChatOptions();
        sized.AdditionalProperties ??= [];
        if (thinkingOff && sized.RawRepresentationFactory is null)
        {
            // Ollama's think: false. A model that thinks first spends its answer budget on it (see FleetNodeConfig.Thinking);
            // a model that cannot think ignores it.
            sized.RawRepresentationFactory = _ => new OllamaChatRequest { Think = false };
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
                string policy = _fitter.Name == "classic" ? "" : $" using {_fitter.Name}";
                logger.LogInformation(
                    "A conversation with {Model} outgrew its {Ceiling}-token window: left out its oldest tool calls and shortened old output, from about {Before} to {After} tokens, keeping the task and the latest turns.{Policy}",
                    model, ceiling, (int)(before * scale), (int)(estimate * scale), policy);
            }
        }

        int needed = (int)Math.Min(int.MaxValue - 8192, estimate * scale) + reserve;
        int size;
        lock (_gate)
        {
            size = Sizes.FirstOrDefault(candidate => candidate >= needed, Sizes[^1]);
            if (_keptUntil > DateTimeOffset.UtcNow)
            {
                size = Math.Max(size, _kept);
            }

            size = Math.Min(size, ceiling);
            _kept = size;
            _keptUntil = DateTimeOffset.UtcNow + KeepSize;
        }

        if (needed > ceiling)
        {
            logger.LogWarning(
                "A request to {Model} needs about {Needed} tokens by estimate but the most it may use is {Ceiling}: if the server refuses it, " +
                "it is shortened further. Give this machine a larger contextLength (if its memory allows) or a model with a longer window.",
                model, needed, ceiling);
        }

        sized.AdditionalProperties["num_ctx"] = size;

        // Ollama's native API writes until the window is full unless told otherwise, so a model stuck repeating itself
        // could hold a machine past the network timeout (measured: a worker ran for over five minutes on one call). 4096
        // tokens is room for a file of a few hundred lines in one write_file call; bigger files are what edit_file is for.
        sized.MaxOutputTokens ??= Math.Min(MaxAnswerTokens, size / 2);
        return new Sized(sized, estimate, size, Chosen: true, messages, FollowedShortening: shortened, Ceiling: ceiling);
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
        if (attempt.Prepared.Options.AdditionalProperties?.TryGetValue(FleetRoutingChatClient.RunnerTierKey, out object? tier) == true)
            activity.SetTag("fleet.tier", tier?.ToString());
        if (attempt.Prepared.Options.AdditionalProperties?.TryGetValue(FleetRoutingChatClient.RunnerRoleKey, out object? role) == true)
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
    /// A conversation cut to fit the window from the middle, not the start. Past the window Ollama drops messages from
    /// the start, and the task goes first (measured: a plan step on the hub grew to about 50000 tokens in 34 tool
    /// rounds, lost its task and went round in circles). Here the oldest tool calls go, each with its results, and the
    /// output and follow-ups that stay are shortened, until it fits; the system instructions, the first user message (the
    /// task), the newest check follow-up of a plan step and the latest turns stay whole. A call that stays is never changed:
    /// a model copies the shape of the calls it sees (measured: with an old write_file shown without its content or with a
    /// placeholder in it, a worker's next write_file had no content or the placeholder as its content, 15 times in 15). The
    /// caller's list is not changed.
    /// </summary>
    internal static IReadOnlyList<ChatMessage> FitToWindow(IReadOnlyList<ChatMessage> messages, ChatOptions? options, int budgetTokens, double scale)
    {
        if (EstimateTokens(messages, options) * scale <= budgetTokens)
        {
            return messages;
        }

        List<ChatMessage> fitted = [.. messages];
        bool[] gone = new bool[fitted.Count];
        int[] resultsEnd = ResultsEnds(fitted);
        int task = fitted.FindIndex(message => message.Role == ChatRole.User);
        // The newest check follow-up says what is still failing, and nothing newer replaces it, so it stays whole like the task.
        int latest = fitted.FindLastIndex(message => message.Role == ChatRole.User && FleetPlanStore.FindMarkerId(message.Text) is not null);

        // The latest turns can hold whole files (measured: a retry on the hub stayed at 29000 of its 28672 tokens after
        // every older turn was shortened, because its last turns wrote a file and read it back). The older of those go
        // too when the older ones are not enough, but never the last call and its result, which the model is acting on.
        if (!ShortenUntilItFits(0, fitted.Count - KeepRecentMessages, ShortenStep))
        {
            ShortenUntilItFits(Math.Max(0, fitted.Count - KeepRecentMessages), fitted.Count - 2, 1);
        }

        return fitted.Where((_, index) => !gone[index]).ToList();

        // The turns older than a boundary go or are shortened, and the boundary only stops at a multiple of ShortenStep:
        // between two such steps the oldest part of the conversation reaches the model unchanged, so Ollama keeps its work on it.
        bool ShortenUntilItFits(int from, int to, int step)
        {
            for (int index = from; index < to; index++)
            {
                if (!gone[index] && index != task && index != latest && fitted[index].Role != ChatRole.System)
                {
                    if (resultsEnd[index] >= 0)
                    {
                        // A call and its results go together, or not at all.
                        if (resultsEnd[index] < to)
                        {
                            Array.Fill(gone, true, index, resultsEnd[index] - index + 1);
                        }
                    }
                    else if (Shortened(fitted[index]) is { } shorter)
                    {
                        fitted[index] = shorter;
                    }
                }

                bool boundary = (index + 1) % step == 0 || index == to - 1;
                if (boundary && EstimateTokens(fitted.Where((_, at) => !gone[at]).ToList(), options) * scale <= budgetTokens)
                {
                    return true;
                }
            }

            return false;
        }
    }

    // For the message that holds tool calls: the index of the last message that answers them; -1 for any other message.
    private static int[] ResultsEnds(List<ChatMessage> messages)
    {
        int[] ends = new int[messages.Count];
        Array.Fill(ends, -1);
        for (int index = 0; index < messages.Count; index++)
        {
            if (messages[index].Role != ChatRole.Assistant || !messages[index].Contents.Any(content => content is FunctionCallContent))
            {
                continue;
            }

            int last = index;
            while (last + 1 < messages.Count && messages[last + 1].Role == ChatRole.Tool && messages[last + 1].Contents.Any(content => content is FunctionResultContent))
            {
                last++;
            }

            ends[index] = last > index ? last : -1;
        }

        return ends;
    }

    /// <summary>
    /// How many messages the shortened part of a conversation grows by at a time. Ollama keeps its work on the start of a
    /// prompt only while that start is unchanged (measured on a 15000-token prompt: the same prompt again took 0.2 s, with
    /// text added at its end 2 s, with one word changed near its start 28 s). Shortened one message at a time, the start
    /// changed at every call and a worker re-read nearly all of its window each time; in steps, only every few calls.
    /// </summary>
    internal const int ShortenStep = 8;

    private const int LongPart = 400;

    /// <summary>What stands in for shortened tool output; no tool may write it into a file (see WorkspaceTools).</summary>
    internal const string RemovedMarker = "[the rest was removed to keep this conversation inside the model's window]";

    private const string Removed = " " + RemovedMarker;

    private static ChatMessage? Shortened(ChatMessage message)
    {
        bool changed = false;
        var contents = new List<AIContent>(message.Contents.Count);
        foreach (AIContent content in message.Contents)
        {
            switch (content)
            {
                case FunctionResultContent result when result.Result?.ToString() is { Length: > LongPart } text:
                    contents.Add(new FunctionResultContent(result.CallId, text[..200] + Removed));
                    changed = true;
                    break;
                case TextContent text when message.Role == ChatRole.Assistant && text.Text is { Length: > 4 * LongPart }:
                    contents.Add(new TextContent(text.Text[..LongPart] + Removed));
                    changed = true;
                    break;
                // The check output of an earlier round of a plan step, sent back to the model as a follow-up message: the newer
                // rounds say what is still failing, so the old text can go. (FitToWindow never passes the task, the first user
                // message, or the newest such follow-up, which stays whole; neither is anyone's own message in a chat. Only an
                // older follow-up that carries a plan's marker is shortened here.)
                case TextContent text when message.Role == ChatRole.User && text.Text is { Length: > 4 * LongPart } &&
                                           FleetPlanStore.FindMarkerId(text.Text) is not null:
                    contents.Add(new TextContent(text.Text[..(2 * LongPart)] + Removed));
                    changed = true;
                    break;
                default:
                    contents.Add(content);
                    break;
            }
        }

        return changed
            ? new ChatMessage(message.Role, contents) { AuthorName = message.AuthorName, MessageId = message.MessageId, AdditionalProperties = message.AdditionalProperties }
            : null;
    }

    // See CharactersPerToken; erring high only costs a little memory.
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

    // model_info carries "<architecture>.context_length"; a model with a scaled window reports the scaled one there.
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
