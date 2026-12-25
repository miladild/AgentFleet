namespace AgentFleet.Tests;

// A passing check does not end the round: the model does, when the step is done. While a file the step lists is still as it was, the reply
// names it.
public sealed partial class EditCheckGateTests
{
    private const string Cart = "src/cart.ts";
    private const string EveryFileChanged = "All checks pass. They do not test everything: compare the step's text with your code once more.";

    private static MemoryFiles TwoSeededFiles()
    {
        MemoryFiles files = SeededFiles();
        files.Seed(Cart, "c0");
        return files;
    }

    [Fact]
    public async Task A_passing_check_names_the_listed_files_that_are_left_and_then_asks_for_a_last_look()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing).RunAsync, unchangedListed: [Path3, Cart]);

        string first = await Write(gate, files, Path3, "v1");

        Assert.False(gate.StopRequested);
        Assert.StartsWith("Wrote src/shop.ts\nThe check passed, but these files listed for this step were not changed: src/cart.ts.", first);
        Assert.Contains("Edit src/cart.ts now with edit_file or write_file", first);
        Assert.Contains("call the report_blocker tool with that file's name", first);
        Assert.DoesNotContain("The fleet runs the final check now.", first);
        Assert.EndsWith("\n[Check after this edit: 0 failing, best so far 0. This is the best state so far.]", first);

        string second = await Write(gate, files, Cart, "c1");

        Assert.False(gate.StopRequested);
        Assert.Contains(EveryFileChanged, second);
    }

    [Fact]
    public async Task A_passing_check_leaves_the_end_of_the_round_to_the_model_and_a_limit()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing).RunAsync, unchangedListed: [Path3]);

        Assert.Contains(EveryFileChanged, await Write(gate, files, "./src\\shop.ts", "v1"));
        for (int edit = 2; edit <= 9; edit++)
        {
            await Write(gate, files, Path3, $"v{edit}");
            Assert.False(gate.StopRequested);
        }

        string last = await Write(gate, files, Path3, "v10");

        Assert.True(gate.StopRequested);
        Assert.Contains("All checks pass. The fleet runs the final check now.", last);
        Assert.Equal("v10", files.Text(Path3));
    }

    [Fact]
    public async Task A_listed_file_put_back_to_its_first_text_counts_as_unchanged()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Failing(1), Failing(1), Passing).RunAsync, unchangedListed: [Path3, Cart]);

        await Write(gate, files, Cart, "c1");
        await Write(gate, files, Cart, "c0");
        string reply = await Write(gate, files, Path3, "v1");

        Assert.False(gate.StopRequested);
        Assert.Contains("were not changed: src/cart.ts.", reply);
    }

    [Fact]
    public async Task A_listed_file_that_a_command_changed_is_not_asked_for()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Failing(1), Passing).RunAsync, unchangedListed: [Path3, Cart]);

        await Write(gate, files, Path3, "v1");
        files.Seed(Cart, "written by a command");

        Assert.Contains(EveryFileChanged, await Write(gate, files, Path3, "v2"));
    }

    [Fact]
    public async Task A_state_that_passed_is_put_back_when_a_later_edit_fails_without_naming_a_test()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing, "Exit code: 1\n--- stdout ---\nkilled").RunAsync, unchangedListed: [Path3, Cart]);

        await Write(gate, files, Path3, "v1");
        await Write(gate, files, Cart, "broken");
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.True(summary.FinalRestored);
        Assert.Equal("v1", files.Text(Path3));
        Assert.Equal("c0", files.Text(Cart));
    }

    [Fact]
    public async Task A_new_file_in_a_listed_folder_counts_as_a_change_of_that_folder()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing).RunAsync, unchangedListed: ["src/pages"]);

        Assert.Contains(EveryFileChanged, await Write(gate, files, "src/pages/home.ts", "new"));
    }

    [Fact]
    public async Task A_listed_file_the_tools_refuse_does_not_keep_the_round_going()
    {
        var files = SeededFiles();
        files.RefusedKeys.Add("src/linked.ts");
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing).RunAsync, unchangedListed: [Path3, "src/linked.ts"]);

        Assert.Contains(EveryFileChanged, await Write(gate, files, Path3, "v1"));
    }

    [Fact]
    public async Task Edits_after_a_passing_check_that_reach_no_other_listed_file_end_the_round_at_the_patience()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing).RunAsync, unchangedListed: [Path3, Cart]);

        await Write(gate, files, Path3, "v1");
        for (int edit = 2; edit <= 4; edit++)
        {
            await Write(gate, files, Path3, $"v{edit}");
            Assert.False(gate.StopRequested);
        }

        string last = await Write(gate, files, Path3, "v5");

        Assert.True(gate.StopRequested);
        Assert.Contains("The fleet runs the final check now.", last);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.True(summary.Stopped);
        Assert.Equal(0, summary.Best!.Value.Failures);
        Assert.Equal("v5", files.Text(Path3));
    }

    [Fact]
    public async Task Edits_that_break_and_repair_a_passing_check_in_turn_still_end_the_round()
    {
        var files = TwoSeededFiles();
        string[] alternating = [.. Enumerable.Range(0, 20).Select(index => index % 2 == 0 ? Passing : Failing(3))];
        EditCheckGate gate = NewGate(files, new ScriptedCheck([Failing(2), .. alternating]).RunAsync, unchangedListed: [Path3, Cart]);

        int edits = 0;
        while (!gate.StopRequested && edits < 20) await Write(gate, files, Path3, $"v{++edits}");

        Assert.True(gate.StopRequested);
        Assert.InRange(edits, 2, 10);
        await gate.FinishAsync(CancellationToken.None);
        Assert.Equal("c0", files.Text(Cart));
    }

    [Fact]
    public async Task A_break_after_a_passing_check_ends_with_the_passing_state_put_back()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing, Failing(4)).RunAsync, unchangedListed: [Path3, Cart]);

        await Write(gate, files, Path3, "v1");
        await Write(gate, files, Cart, "broken");
        Assert.False(gate.StopRequested);

        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.True(summary.FinalRestored);
        Assert.Equal(0, summary.Best!.Value.Failures);
        Assert.Equal("v1", files.Text(Path3));
        Assert.Equal("c0", files.Text(Cart));
    }

    [Fact]
    public async Task Breaks_that_go_on_after_a_passing_check_are_put_back_and_end_the_round()
    {
        var files = TwoSeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing, Failing(4)).RunAsync, unchangedListed: [Path3, Cart]);

        await Write(gate, files, Path3, "v1");
        for (int edit = 1; edit <= 8; edit++)
        {
            Assert.False(gate.StopRequested);
            await Write(gate, files, Cart, $"broken {edit}");
        }

        Assert.True(gate.StopRequested);
        Assert.Equal("v1", files.Text(Path3));
        Assert.Equal("c0", files.Text(Cart));
    }
}
