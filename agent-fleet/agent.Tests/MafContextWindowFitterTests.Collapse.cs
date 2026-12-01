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
        var mergedMessages = MergedMessages(fitted, "[earlier tool calls, shortened]");

        Assert.Single(mergedMessages);
        var mergedMessage = mergedMessages[0];

        // Message must contain only TextContent
        Assert.All(mergedMessage.Contents, content => Assert.IsType<TextContent>(content));

        // Check structure
        var mergedText = ((TextContent)mergedMessage.Contents[0]).Text;
        Assert.StartsWith("[earlier tool calls, shortened]\n", mergedText);

        // Check numbered lines exist (at least 10)
        var lines = mergedText.Split('\n');
        var numberedLines = lines.Where(l => char.IsDigit(l.FirstOrDefault()) && l.Contains(". ")).ToList();
        Assert.True(numberedLines.Count >= 10);

        // Check line that mentions file.txt
        var fileLineLine = numberedLines.FirstOrDefault(l => l.Contains("file.txt"));
        Assert.NotNull(fileLineLine);
        Assert.Contains("...", fileLineLine);
        Assert.True(fileLineLine.Length < 700);
        Assert.DoesNotContain(new string('x', 200), fileLineLine);

        // Check RemovedMarker appears at most once per line
        foreach (var line in numberedLines)
        {
            int markerCount = line.Split(ContextSizeChatClient.RemovedMarker, StringSplitOptions.None).Length - 1;
            Assert.True(markerCount <= 1);
        }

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
                        t.Text.StartsWith("[earlier tool calls"));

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

        // Find the merged message (should have header "[earlier tool calls, shortened]")
        var mergedMessages = MergedMessages(fitted, "[earlier tool calls, shortened]");

        // Must have at least one merged message
        Assert.NotEmpty(mergedMessages);

        var mergedText = ((TextContent)mergedMessages[0].Contents[0]).Text;

        // Check precondition: if whitespace is NOT flattened, the merged text would contain
        // the original newlines, carriage returns, and tabs from the tool results.
        // The result strings are:
        //   "File written:\nLine 1\r\nLine 2\twith\ttabs"
        //   "Content:\nMultiple\n\nlines\r\nwith\r\rwhitespace"
        // These contain 5 embedded \n + 3 embedded \r + 2 embedded \t = 10 embedded whitespace chars

        // When split by '\n', without flattening we'd get many more array elements.
        // With flattening, each tool result becomes one line: "File written: Line 1 Line 2 with tabs" (space-separated).
        var lines = mergedText.Split('\n');

        // First line is the header
        Assert.Equal("[earlier tool calls, shortened]", lines[0]);

        // Count of numbered lines: each should start with a digit and contain ". "
        var numberedLines = lines.Skip(1)
            .Where(l => !string.IsNullOrWhiteSpace(l) && char.IsDigit(l[0]) && l.Contains(". "))
            .ToList();

        // Must have at least 2 numbered lines for our 2 tool calls
        Assert.True(numberedLines.Count >= 2,
            $"Expected at least 2 numbered lines for the tool calls. Got {numberedLines.Count}.");

        // Check that the merged message has NOT been fragmented by embedded newlines.
        // The plan specifies: "the merged message has NO line other than the header that does not start with its number".
        // If whitespace was NOT flattened, we'd have many non-numbered lines from the embedded
        // newlines in the tool results. Every line after the header must start with its number.
        var nonNumberedLines = lines.Skip(1)
            .Where(l => !string.IsNullOrWhiteSpace(l) && (!char.IsDigit(l[0]) || !l.Contains(". ")))
            .ToList();

        // Assert that all non-empty lines start with a number (no fragmentation).
        Assert.Empty(nonNumberedLines);
    }
}
