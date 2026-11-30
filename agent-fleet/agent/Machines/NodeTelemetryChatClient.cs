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

internal sealed class NodeTelemetryChatClient(IChatClient inner, string? nodeName, string model) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        SetTags(list, options);
        try
        {
            return await base.GetResponseAsync(list, options, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            SetFailure(exception);
            throw;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        SetTags(list, options);
        IAsyncEnumerator<ChatResponseUpdate> updates;
        try { updates = base.GetStreamingResponseAsync(list, options, cancellationToken).GetAsyncEnumerator(); }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            SetFailure(exception);
            throw;
        }

        await using (updates)
        {
            while (true)
            {
                bool hasUpdate;
                try { hasUpdate = await updates.MoveNextAsync(); }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    SetFailure(exception);
                    throw;
                }
                if (!hasUpdate)
                {
                    yield break;
                }

                yield return updates.Current;
            }
        }
    }

    private void SetTags(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        Activity? activity = Activity.Current;
        if (activity is null) return;
        activity.SetTag("fleet.node", nodeName);
        activity.SetTag("fleet.model", model);
        activity.SetTag("fleet.followed_trim", false);
        activity.SetTag("fleet.prompt_tokens_estimate", ContextSizeChatClient.EstimateTokens(messages, options));
        if (options?.AdditionalProperties?.TryGetValue(FleetRoutingChatClient.RunnerTierKey, out object? tier) == true)
            activity.SetTag("fleet.tier", tier?.ToString());
        if (options?.AdditionalProperties?.TryGetValue(FleetRoutingChatClient.RunnerRoleKey, out object? role) == true)
            activity.SetTag("fleet.role", role?.ToString());
    }

    private static void SetFailure(Exception exception)
    {
        HttpRequestException? http = (exception as HttpRequestException) ?? (exception.InnerException as HttpRequestException);
        Activity.Current?.SetTag("fleet.http_status", http?.StatusCode is { } status ? $"{(int)status}" : "none");
        Activity.Current?.SetStatus(ActivityStatusCode.Error);
    }
}
