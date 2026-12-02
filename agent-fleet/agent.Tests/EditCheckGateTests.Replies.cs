namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public void Problem_lines_are_at_most_eight_lines()
    {
        string output = "Exit code: 1\n" + string.Join('\n', Enumerable.Range(1, 30).Select(index => $"ERROR: problem number {index}"));

        string[] lines = EditCheckGate.ProblemLines(output).Split('\n');

        Assert.Equal(8, lines.Length);
        Assert.Equal("ERROR: problem number 1", lines[0]);
        Assert.Equal("ERROR: problem number 8", lines[7]);
    }

    [Fact]
    public void Problem_lines_are_cut_at_nine_hundred_characters_not_dropped()
    {
        string first = "Error: " + new string('a', 400);
        string second = "Error: " + new string('b', 400);
        string third = "Error: " + new string('c', 400);
        string output = string.Join('\n', first, second, third);

        string block = EditCheckGate.ProblemLines(output);

        // Two full lines and their breaks take 816 characters; the third line is cut to the 84 that remain.
        Assert.Equal($"{first}\n{second}\n{third[..84]}", block);
        Assert.Equal(900, block.Length);
    }

    [Fact]
    public void A_single_very_long_error_line_is_cut_to_nine_hundred_characters()
    {
        string longLine = "Error: " + new string('x', 2000);

        Assert.Equal(longLine[..900], EditCheckGate.ProblemLines(longLine));
    }

    [Fact]
    public void Problem_lines_start_at_the_first_error_like_line()
    {
        const string output = "header line A\nhello world\nError: boom\nlast line";

        Assert.Equal("Error: boom\nlast line", EditCheckGate.ProblemLines(output));
    }

    [Fact]
    public async Task The_restore_reply_quotes_the_first_expected_and_actual_lines_when_the_output_has_them()
    {
        var files = SeededFiles();
        string assertion = Failing(8) + "\n    AssertionError: expected 'open' to equal 'closed'\n    expected: \"closed\"\n    actual: \"open\"";
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(7), Failing(6), Failing(8), Failing(8), Failing(8), assertion).RunAsync);
        for (int edit = 1; edit <= 4; edit++) await Write(gate, files, Path3, $"v{edit}");

        string restored = await Write(gate, files, Path3, "v5");

        Assert.Contains("Restored: the last 4 edits did not help.", restored);
        Assert.Contains("The first failing test:\n✖ shop session case 8 (1ms)\n    AssertionError: expected 'open' to equal 'closed'\n    expected: \"closed\"\n    actual: \"open\"", restored);
    }

    [Fact]
    public async Task The_restore_reply_has_no_first_failing_test_when_the_output_has_no_expected_line()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(7), Failing(6), Failing(8), Failing(8), Failing(8), Failing(8)).RunAsync);
        for (int edit = 1; edit <= 4; edit++) await Write(gate, files, Path3, $"v{edit}");

        string restored = await Write(gate, files, Path3, "v5");

        Assert.Contains("Restored: the last 4 edits did not help.", restored);
        Assert.DoesNotContain("The first failing test:", restored);
    }

    [Fact]
    public void The_suffix_and_refusal_wording_are_fixed()
    {
        Assert.Equal(
            "[Check after this edit: 4 failing, best so far 3. It did not improve on the best state.]",
            EditCheckGate.SuffixLine(new RoundScore(true, 4), new RoundScore(true, 3), "It did not improve on the best state."));
        Assert.Equal(
            "[Check after this edit: does not load, best so far 3. The edit was undone.]",
            EditCheckGate.SuffixLine(new RoundScore(false, 1), new RoundScore(true, 3), "The edit was undone."));
    }

    [Fact]
    public async Task The_summary_says_in_one_line_what_the_gate_did()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), DoesNotLoad).RunAsync);
        await Write(gate, files, Path3, "broken");

        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.Equal("2 checks, 1 refused, 0 restored, best 3 failing, not switched off.", summary.Describe());
    }
}
