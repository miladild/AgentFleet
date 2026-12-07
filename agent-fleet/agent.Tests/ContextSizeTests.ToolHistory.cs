using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    [Fact]
    public async Task A_conversation_that_outgrows_the_window_loses_old_tool_output_but_never_its_task()
    {
        string task = "Implement the holidays. " + new string('t', 2_000);
        List<ChatMessage> conversation =
        [
            new(ChatRole.System, "You carry out one plan step."),
            new(ChatRole.User, task)
        ];
        for (int round = 0; round < 20; round++)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c{round}", "write_file", new Dictionary<string, object?> { ["path"] = "src/a.ts", ["content"] = new string('w', 3_000) })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"c{round}", new string('r', 4_000))]));
        }

        var inner = new Reports(10_000);
        ContextSizeChatClient client = new(inner, new HttpClient(ReplyHandler.Fixed()) { BaseAddress = new Uri("http://node:11434/") }, NullLogger.Instance, new ContextSizeSettings("m", 32768));
        IReadOnlyList<ChatMessage> sent = null!;
        inner.Seen = messages => sent = messages;

        await client.GetResponseAsync(conversation);

        Assert.Equal(32768, inner.Sizes.Single());
        Assert.True(ContextSizeChatClient.EstimateTokens(sent, null) + 4096 <= 32768);
        Assert.True(sent.Count < conversation.Count); // the oldest calls, each with its results, are left out
        Assert.Equal(task, sent[1].Text);
        Assert.Equal(new string('r', 4_000), ((FunctionResultContent)sent[^1].Contents[0]).Result); // the latest turns stay whole
        AssertCallsAreWholeAndAnswered(sent, conversation);
        Assert.Equal(42, conversation.Count); // the caller's list is untouched
        Assert.Equal(new string('r', 4_000), ((FunctionResultContent)conversation[3].Contents[0]).Result);
    }

    // The model copies the shape of the calls it sees: a call that is kept is kept exactly, and has its results, and every
    // result that is kept has its call.

    [Fact]
    public void Latest_turns_that_hold_whole_files_go_too_but_never_the_last_call_and_its_result()
    {
        string task = "Implement the holidays. " + new string('t', 2_000);
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, task)];
        for (int round = 0; round < 3; round++)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c{round}", "write_file", new Dictionary<string, object?> { ["path"] = "src/a.ts", ["content"] = new string('w', 20_000) })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"c{round}", new string('r', 20_000))]));
        }

        // Three rounds are the six latest turns, and together they are about 48000 tokens.
        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(conversation, null, 28_672, 1.0);

        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 28_672);
        Assert.Equal(task, fitted[1].Text);
        AssertCallsAreWholeAndAnswered(fitted, conversation);
        Assert.Equal(new string('w', 20_000), ((FunctionCallContent)fitted[^2].Contents[0]).Arguments!["content"]);
        Assert.Equal(new string('r', 20_000), ((FunctionResultContent)fitted[^1].Contents[0]).Result);
    }

    [Fact]
    public void Calls_that_reach_into_the_latest_turns_stay_with_all_their_results()
    {
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, "Implement the cache.")];
        for (int round = 0; round < 12; round++)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"old{round}", "run_command", new Dictionary<string, object?> { ["command"] = "node --test" })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"old{round}", new string('r', 9_000))]));
        }

        // Two calls in one turn, each answered in a message of its own: the second answer is among the six latest messages.
        conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("a", "read_file", new Dictionary<string, object?> { ["path"] = "src/a.js" }), new FunctionCallContent("b", "read_file", new Dictionary<string, object?> { ["path"] = "src/b.js" })]));
        conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("a", "file a")]));
        conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("b", "file b")]));
        for (int round = 0; round < 2; round++)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"new{round}", "run_command", new Dictionary<string, object?> { ["command"] = "node --test" })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"new{round}", "ok")]));
        }

        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(conversation, null, 1_000, 1.0);

        Assert.True(fitted.Count < conversation.Count);
        Assert.Contains(fitted, message => message.Contents.OfType<FunctionCallContent>().Any(call => call.CallId == "a"));
        AssertCallsAreWholeAndAnswered(fitted, conversation);
    }

    [Fact]
    public void Thirty_five_tool_rounds_and_four_repair_messages_keep_the_task_and_the_latest_turns_whole()
    {
        string task = "Implement the holidays. [plan:0123456789abcdef0123456789abcdef] " + new string('t', 2_000);
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, task)];
        for (int round = 0; round < 35; round++)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c{round}", "run_command", new Dictionary<string, object?> { ["command"] = "npm test " + new string('a', 3_000) })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"c{round}", $"Exit code: 1 round {round} " + new string('r', 4_000))]));
            if (round % 9 == 8)
            {
                // A follow-up after a failed check, as the plan runner sends it, carrying the plan's marker.
                conversation.Add(new ChatMessage(ChatRole.User, $"Round {round / 9 + 2}: the approved check did not pass yet. " + new string('o', 3_000) + " [plan:0123456789abcdef0123456789abcdef]"));
            }
        }

        string[] before = conversation.Select(message => message.Text).ToArray();
        int toolResults = conversation.Count(message => message.Role == ChatRole.Tool);
        Assert.True(toolResults >= 30);

        IReadOnlyList<ChatMessage> fitted = ContextSizeChatClient.FitToWindow(conversation, null, 28_672, 1.0);

        Assert.True(ContextSizeChatClient.EstimateTokens(fitted, null) <= 28_672);
        Assert.True(fitted.Count < conversation.Count); // the oldest calls, each with its results, are left out
        Assert.Equal(task, fitted[1].Text); // the task stays whole
        AssertCallsAreWholeAndAnswered(fitted, conversation);
        string[] after = fitted.Select(message => message.Text).ToArray();
        Assert.Equal(before[^6..], after[^6..]); // the latest turns stay whole
        Assert.Equal(new string('r', 4_000), ((FunctionResultContent)fitted[^1].Contents[0]).Result?.ToString()![^4_000..]);
        // An old follow-up that is kept is shortened: the newer rounds say what is still failing.
        ChatMessage[] followUps = fitted.Where(message => message.Role == ChatRole.User && message.Text.StartsWith("Round ", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(followUps);
        Assert.Contains(followUps.SkipLast(1), message => message.Text.Contains("removed to keep this conversation", StringComparison.Ordinal));
        // A message that is not a plan's follow-up (a person's own long message in a chat) is not touched.
        List<ChatMessage> chat = [new(ChatRole.User, "first question"), .. conversation.Skip(2).Take(40), new(ChatRole.User, new string('p', 6_000)), .. conversation.Skip(42).Take(30)];
        Assert.Equal(new string('p', 6_000), ContextSizeChatClient.FitToWindow(chat, null, 20_000, 1.0).First(message => message.Role == ChatRole.User && message.Text.StartsWith("ppp", StringComparison.Ordinal)).Text);
    }

    private const string CheckMarker = "[plan:0123456789abcdef0123456789abcdef]";
    private const string WhereItFailed = "Where it failed (each failing test as written, or the source line a stack frame names):";

    // Tool rounds of one call and one long result each, as a plan step makes them.
}
