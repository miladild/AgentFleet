using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// A model that answers each request with the tool call its script gives for that round, and
/// with plain text once the script runs out. Counts the requests it has answered.
/// </summary>
internal sealed class ScriptedToolCallModel(Func<int, FunctionCallContent?> call, string finalText = "done") : ChatClientStub
{
    /// <summary>
    /// The number of requests answered so far, including the one that ended the script.
    /// </summary>
    public int Requests { get; private set; }

    /// <summary>
    /// Answers the next request with the scripted tool call, or with the final text when the script has no call left.
    /// </summary>
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        int round = Requests++;
        FunctionCallContent? next = call(round);
        ChatMessage reply = next is null
            ? new ChatMessage(ChatRole.Assistant, finalText)
            : new ChatMessage(ChatRole.Assistant, [next]);
        return Task.FromResult(new ChatResponse(reply));
    }

    /// <summary>
    /// Calls one tool with each argument set in turn, one call per round.
    /// </summary>
    public static ScriptedToolCallModel Calling(string tool, params Dictionary<string, object?>[] calls) =>
        new(round => round < calls.Length ? new FunctionCallContent($"call-{round}", tool, calls[round]) : null);

    /// <summary>
    /// Runs each command in turn with the run_command tool, one command per round.
    /// </summary>
    public static ScriptedToolCallModel RunCommands(params string[] commands) =>
        new(round => round < commands.Length
            ? new FunctionCallContent($"call-{round}", "run_command", new Dictionary<string, object?> { ["command"] = commands[round] })
            : null);

    /// <summary>
    /// Edits one distinct file per round for the given number of rounds.
    /// </summary>
    public static ScriptedToolCallModel EditFiles(int rounds) =>
        new(round => round < rounds
            ? new FunctionCallContent($"call-{round}", "edit_file", new Dictionary<string, object?> { ["path"] = $"file-{round}.ts" })
            : null);

    /// <summary>
    /// Plays back the given tool calls in order, one per round, keeping each call's own id.
    /// </summary>
    public static ScriptedToolCallModel Script(IReadOnlyList<FunctionCallContent> script) =>
        new(round => round < script.Count ? script[round] : null);
}
