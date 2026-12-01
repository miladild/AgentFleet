using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    [Fact]
    public void A_chat_without_a_plan_marker_is_fitted_as_before()
    {
        List<ChatMessage> chat = [new(ChatRole.System, "You answer questions."), new(ChatRole.User, new string('q', 4_000))];
        for (int turn = 0; turn < 6; turn++)
        {
            chat.Add(new ChatMessage(ChatRole.Assistant, new string('a', 3_000)));
            chat.Add(new ChatMessage(ChatRole.User, new string((char)('b' + turn), 3_000)));
        }

        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(chat, null, 6_000, 1.0);

        // Only the assistant's own older long answers are shortened, as they always were. No message of this chat is a plan's
        // follow-up, so the user messages (the task and every later one) are never shortened.
        Assert.Equal(
            new[] { "system:21", "user:4000", "assistant:475", "user:3000", "assistant:475", "user:3000", "assistant:475", "user:3000", "assistant:475", "user:3000", "assistant:475", "user:3000", "assistant:3000", "user:3000" },
            fitted.Select(message => $"{message.Role}:{message.Text.Length}").ToArray());
    }

    [Fact]
    public void The_shortened_part_of_a_growing_conversation_changes_in_steps_so_the_model_server_keeps_its_work_on_the_start()
    {
        // A worker alternating a file write (the file in the call) with a test run (a long output), as measured on a real
        // step: about 25 tool calls a round, and Ollama re-reads from the first token that differs from the call before.
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step. " + new string('s', 1_000)), new(ChatRole.User, "Implement the cache. " + new string('t', 2_000))];
        IReadOnlyList<ChatMessage>? previous = null;
        long reread = 0;
        long whole = 0;
        int calls = 0;
        for (int call = 0; call < 80; call++)
        {
            bool write = call % 2 == 0;
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c{call}", write ? "write_file" : "run_command",
                write ? new Dictionary<string, object?> { ["path"] = "src/lru.js", ["content"] = new string('w', 3_000) + call }
                      : new Dictionary<string, object?> { ["command"] = "node --test" })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"c{call}", write ? "Wrote src/lru.js" : "not ok 1 " + new string('r', 9_000) + call)]));

            IReadOnlyList<ChatMessage> sent = ContextSizeChatClient.FitToWindow(conversation, null, 28_672, 1.0);
            Assert.True(ContextSizeChatClient.EstimateTokens(sent, null) <= 28_672);
            if (previous is not null && call >= 30)
            {
                int firstChanged = FirstDifference(previous, sent);
                reread += ContextSizeChatClient.EstimateTokens(sent.Skip(firstChanged).ToList(), null);
                whole += ContextSizeChatClient.EstimateTokens(sent, null);
                calls++;
            }

            previous = sent;
        }

        // Shortened one message at a time the model server re-read about nine tenths of its prompt at every call.
        Assert.True(reread < whole * 0.4, $"The model server re-read {reread} of {whole} tokens over {calls} calls ({100.0 * reread / whole:0}%).");
    }
}
