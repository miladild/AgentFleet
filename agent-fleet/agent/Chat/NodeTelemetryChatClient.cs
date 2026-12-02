using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Wraps a chat client so each call tags the current telemetry span with the node, model, role and tier, and records the
/// HTTP status when a call fails. Used only when telemetry is on.
/// </summary>
internal sealed class NodeTelemetryChatClient(IChatClient inner, string? nodeName, string model) : DelegatingChatClient(inner)
{
    /// <summary>Sends a one-shot chat request, tagging the span first and recording the failure if the call throws.</summary>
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

    /// <summary>Streams a chat reply from the inner client, with the same telemetry tags and failure recording as the one-shot call.</summary>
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
        if (RunnerCallContext.TryTelemetryTier(options, out object? tier))
            activity.SetTag("fleet.tier", tier?.ToString());
        if (RunnerCallContext.TryTelemetryRole(options, out object? role))
            activity.SetTag("fleet.role", role?.ToString());
    }

    private static void SetFailure(Exception exception)
    {
        HttpRequestException? http = (exception as HttpRequestException) ?? (exception.InnerException as HttpRequestException);
        Activity.Current?.SetTag("fleet.http_status", http?.StatusCode is { } status ? $"{(int)status}" : "none");
        Activity.Current?.SetStatus(ActivityStatusCode.Error);
    }
}
