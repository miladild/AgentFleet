using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Closes a turn that ended in the middle of a reply. When a call ends the turn (a refusal, a saved plan, the last allowed round), the
/// reply's later calls have no result yet. The framework's agent has a function loop of its own around the fleet's, and that loop would
/// run them without the fleet's tool policy, approvals and file guard, and ask the model again. Each of them gets a result here that says
/// it was not run, so nothing is left for that loop. A call of a tool the client declared (the editor's or the browser's own) stays
/// open: the client runs it.
/// </summary>
/// <param name="innerClient">The client that runs the fleet's function loop.</param>
internal sealed class EndedTurnChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    /// <summary>The result of a call that was not run.</summary>
    internal const string NotRun = "Not run: the turn ended before this call.";

    /// <inheritdoc/>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken);
        List<AIContent> results = ResultsForOpenCalls(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>(), options);
        if (results.Count > 0)
        {
            response.Messages.Add(new ChatMessage(ChatRole.Tool, results));
        }

        return response;
    }

    /// <inheritdoc/>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var calls = new List<FunctionCallContent>();
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            calls.AddRange(update.Contents.OfType<FunctionCallContent>());
            yield return update;
        }

        List<AIContent> results = ResultsForOpenCalls(calls, options);
        if (results.Count > 0)
        {
            string id = Guid.NewGuid().ToString("N");
            yield return new ChatResponseUpdate(ChatRole.Tool, results) { MessageId = id, ResponseId = id };
        }
    }

    // The function loop marks each call it has answered as informational; the outer loop runs every call without that mark.
    private static List<AIContent> ResultsForOpenCalls(IEnumerable<FunctionCallContent> calls, ChatOptions? options) =>
        [.. calls.Where(call => !call.InformationalOnly && !IsDeclaredByClient(call.Name, options)).Select(call => new FunctionResultContent(call.CallId, NotRun))];

    // The backend can run its own tools; of a client's tool it has only the declaration.
    private static bool IsDeclaredByClient(string toolName, ChatOptions? options) =>
        options?.Tools?.FirstOrDefault(tool => tool.Name == toolName) is AIFunctionDeclaration and not AIFunction;
}
