#pragma warning disable MAAI001

using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class MafContextWindowFitterTests
{
    // Collapse - collapsed lines are valid, deterministic, with merged message.
    [Fact]
    public async Task I8_collapse_lines_valid()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);

        // INSERT large write_file at index 2 (right after task) so it falls in collapsed region
        input.Insert(2, new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("large_write", "write_file",
                new Dictionary<string, object?> { ["path"] = "file.txt", ["content"] = new string('x', 5_000) })]));
        input.Insert(3, new ChatMessage(ChatRole.Tool,
            [new FunctionResultContent("large_write", "Wrote file")]));

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        // Must compact
        Assert.NotSame(fitted, input);
        Assert.Equal(0, fitter.FallbackCount);

        // Exactly ONE merged message
        var mergedMessages = MergedMessages(fitted, ContextLimits.EarlierCallsSummary);

        Assert.Single(mergedMessages);
        var mergedMessage = mergedMessages[0];

        // Message must contain only TextContent
        Assert.All(mergedMessage.Contents, content => Assert.IsType<TextContent>(content));

        // One short sentence that counts the calls by tool name; the written content never appears.
        var mergedText = ((TextContent)mergedMessage.Contents[0]).Text;
        Assert.DoesNotContain('\n', mergedText);
        Assert.Contains("write_file", mergedText);
        Assert.True(mergedText.Length < 700);
        Assert.DoesNotContain(new string('x', 200), mergedText);

        // Last six messages of output equal input's last six by Signature
        Assert.True(fitted.Count >= 6);
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(
                ContextWindowTestHelper.Signature(fitted[fitted.Count - 6 + i]),
                ContextWindowTestHelper.Signature(input[input.Count - 6 + i]));
        }
    }

    // Merge is deterministic.
    [Fact]
    public async Task Collapse_merge_is_deterministic()
    {
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);

        var fitter1 = new MafContextWindowFitter(collapseToolResults: true);
        IReadOnlyList<ChatMessage> fitted1 = await fitter1.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
        var sigs1 = fitted1.Select(ContextWindowTestHelper.Signature).ToList();

        var fitter2 = new MafContextWindowFitter(collapseToolResults: true);
        IReadOnlyList<ChatMessage> fitted2 = await fitter2.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
        var sigs2 = fitted2.Select(ContextWindowTestHelper.Signature).ToList();

        Assert.Equal(sigs1, sigs2);
    }

    // Truncate has no merged messages.
    [Fact]
    public async Task Truncate_policy_has_no_merged_message()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: false);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        var mergedCount = fitted
            .Count(m => m.Role == ChatRole.Assistant &&
                        m.Contents.Count == 1 &&
                        m.Contents[0] is TextContent t &&
                        t.Text.StartsWith(ContextLimits.EarlierCallsSummary, StringComparison.Ordinal));

        Assert.Equal(0, mergedCount);
    }

    // Whitespace flattening - collapsed lines contain newlines and tabs which must be flattened to spaces.
    [Fact]
    public async Task H1_whitespace_flattening_collapsed_lines()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);

        // Build a conversation with a large number of rounds to trigger compaction
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);

        // Insert tool calls with results containing newlines, carriage returns, and tabs
        // Insert at index 2, right after the system and task messages
        input.Insert(2, new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("call1", "write_file",
                new Dictionary<string, object?> { ["path"] = "file.txt", ["content"] = "hello world" })]));
        input.Insert(3, new ChatMessage(ChatRole.Tool,
            [new FunctionResultContent("call1", "File written:\nLine 1\r\nLine 2\twith\ttabs")]));

        input.Insert(4, new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("call2", "read_file",
                new Dictionary<string, object?> { ["path"] = "file.txt" })]));
        input.Insert(5, new ChatMessage(ChatRole.Tool,
            [new FunctionResultContent("call2", "Content:\nMultiple\n\nlines\r\nwith\r\rwhitespace")]));

        // Fit with a tight budget to trigger collapse
        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        // Find the merged message
        var mergedMessages = MergedMessages(fitted, ContextLimits.EarlierCallsSummary);

        // Must have at least one merged message
        Assert.NotEmpty(mergedMessages);

        var mergedText = ((TextContent)mergedMessages[0].Contents[0]).Text;

        // The tool results held newlines, carriage returns and tabs; none of them reaches the summary, which is one line.
        Assert.DoesNotContain('\n', mergedText);
        Assert.DoesNotContain('\r', mergedText);
        Assert.DoesNotContain('\t', mergedText);
        Assert.Contains("read_file", mergedText);
    }

    // The summary must not look like something a model can continue as a call written out in its own reply.
    [Fact]
    public async Task The_collapsed_note_has_no_call_syntax_and_no_bracketed_header()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);
        input.Insert(2, new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("c1", "edit_file", new Dictionary<string, object?> { ["path"] = "a.ts", ["oldText"] = "x" })]));
        input.Insert(3, new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "Edited")]));

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        string note = ((TextContent)Assert.Single(MergedMessages(fitted, ContextLimits.EarlierCallsSummary)).Contents[0]).Text;
        Assert.DoesNotContain("[", note);
        Assert.DoesNotContain("(", note);
        Assert.DoesNotContain("{", note);
        Assert.DoesNotContain("->", note);
        Assert.Contains("edit_file", note);
    }

    // Code inside a result, such as "f(); console.log(a);", is not a list of calls: only the tools the model really called are named.
    [Fact]
    public async Task The_collapsed_note_names_only_real_calls_when_a_result_holds_code()
    {
        var fitter = new MafContextWindowFitter(collapseToolResults: true);
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);
        input.Insert(2, new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("c1", "read_file", new Dictionary<string, object?> { ["path"] = "a.ts" })]));
        input.Insert(3, new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "const a = f();\nconsole.log(a);\nrender(a);")]));

        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        string note = ((TextContent)Assert.Single(MergedMessages(fitted, ContextLimits.EarlierCallsSummary)).Contents[0]).Text;
        Assert.Contains("read_file", note);
        Assert.DoesNotContain("console.log", note);
        Assert.DoesNotContain("render", note);
    }

    // A count alone did not tell the model which files it had read. The newest files are named, each once, and only up to a limit.
    [Fact]
    public void The_collapsed_note_names_the_newest_files_up_to_a_limit()
    {
        string reads = string.Join("; ", Enumerable.Range(1, 7).Append(7).Select(file => $"read_file({{\"path\":\"src/{file}.ts\"}}) -> text"));
        ChatMessage[] collapsed =
            [
                new(ChatRole.Assistant, "[earlier tool call] " + reads),
                new(ChatRole.Assistant, "[earlier tool call] edit_file({\"oldText\":\"x\",\"path\":\"src\\\\b.ts\"}) -> Edited"),
                new(ChatRole.Assistant, "[earlier tool call] run_command({\"command\":\"npm test\"}) -> {\"path\":\"not-an-argument.ts\"}")
            ];

        string note = Assert.Single(CollapsedToolCalls.Merge(collapsed)).Text;

        Assert.Equal(
            ContextLimits.EarlierCallsSummary +
            "read_file x8 on src/7.ts, src/6.ts, src/5.ts, src/4.ts, src/3.ts and 2 more; edit_file on src\\b.ts; run_command. " +
            "Their details were left out to save room.",
            note);
    }

    // A path that was cut with its arguments is not a file name, so only the call is counted.
    [Fact]
    public void The_collapsed_note_leaves_out_a_path_that_was_cut()
    {
        ChatMessage[] collapsed = [new(ChatRole.Assistant, "[earlier tool call] read_file({\"path\":\"src/very-lo...) -> text")];

        string note = Assert.Single(CollapsedToolCalls.Merge(collapsed)).Text;

        Assert.Equal(ContextLimits.EarlierCallsSummary + "read_file. Their details were left out to save room.", note);
    }
}
