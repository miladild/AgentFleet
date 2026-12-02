namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public async Task A_breaking_edit_is_undone_byte_for_byte_and_the_reply_says_why()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck(Failing(3), DoesNotLoad);
        EditCheckGate gate = NewGate(files, check.RunAsync);

        string reply = await Write(gate, files, Path3, "broken");

        Assert.Equal("v0", files.Text(Path3));
        Assert.StartsWith("Error: nothing was changed in src/shop.ts. After this edit the project no longer loads:\n", reply);
        Assert.Contains("Transform failed with 1 error:", reply);
        Assert.Contains("ERROR: Expected", reply);
        Assert.Contains("The file is exactly as it was before this edit. Fix the cause in your next edit.", reply);
        Assert.EndsWith("[Check after this edit: does not load, best so far 3. The edit was undone.]", reply);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal(1, summary.Counts.Refused);
    }

    [Fact]
    public async Task A_refused_new_file_is_deleted_again()
    {
        var files = new MemoryFiles();
        var gate = NewGate(files, new ScriptedCheck(Failing(3), DoesNotLoad).RunAsync);

        string reply = await Write(gate, files, "src/new.ts", "const x = ");

        Assert.StartsWith("Error: nothing was changed in src/new.ts.", reply);
        Assert.Null(files.Text("src/new.ts"));
        Assert.Equal(new[] { "src/new.ts", "src/new.ts" }, files.Writes.ToArray());
    }

    [Fact]
    public async Task Refused_edits_do_not_count_as_not_improving()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck(Failing(3), DoesNotLoad, Failing(3), Failing(3), Failing(3), Failing(3));
        EditCheckGate gate = NewGate(files, check.RunAsync);

        await Write(gate, files, Path3, "broken");
        for (int edit = 1; edit <= 3; edit++)
        {
            string reply = await Write(gate, files, Path3, $"same{edit}");
            Assert.DoesNotContain("Restored:", reply);
        }

        string restored = await Write(gate, files, Path3, "same4");

        Assert.Contains("Restored: the last 4 edits did not help.", restored);
    }

    [Fact]
    public async Task The_third_refusal_on_one_path_keeps_the_edit_with_a_warning()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), DoesNotLoad, DoesNotLoad, DoesNotLoad).RunAsync);

        string first = await Write(gate, files, Path3, "broken1");
        string second = await Write(gate, files, Path3, "broken2");
        string third = await Write(gate, files, Path3, "broken3");

        Assert.StartsWith("Error: nothing was changed", first);
        Assert.StartsWith("Error: nothing was changed", second);
        Assert.StartsWith("Warning:", third);
        Assert.Contains("ERROR: Expected", third);
        Assert.Equal("broken3", files.Text(Path3));
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal(2, summary.Counts.Refused);
    }

    [Fact]
    public async Task Two_paths_count_their_refusals_separately()
    {
        var files = SeededFiles();
        files.Seed("src/other.ts", "o0");
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), DoesNotLoad, DoesNotLoad, DoesNotLoad).RunAsync);

        Assert.StartsWith("Error:", await Write(gate, files, Path3, "a1"));
        Assert.StartsWith("Error:", await Write(gate, files, Path3, "a2"));
        Assert.StartsWith("Error:", await Write(gate, files, "src/other.ts", "b1"));
        Assert.Equal("o0", files.Text("src/other.ts"));
    }

    [Fact]
    public async Task Paths_in_different_spellings_are_one_file_for_the_refusals()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), DoesNotLoad, DoesNotLoad, DoesNotLoad).RunAsync);

        Assert.StartsWith("Error:", await Write(gate, files, "src\\Shop.ts", "a1"));
        Assert.StartsWith("Error:", await Write(gate, files, "./src/shop.ts", "a2"));
        Assert.StartsWith("Warning:", await Write(gate, files, "SRC/shop.ts", "a3"));
    }

    [Fact]
    public async Task A_baseline_that_does_not_load_refuses_nothing_and_a_loading_state_becomes_the_best()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(DoesNotLoad, Failing(5), DoesNotLoad).RunAsync);

        string loads = await Write(gate, files, Path3, "v1");
        Assert.Equal("Wrote src/shop.ts\n[Check after this edit: 5 failing, best so far 5. This is the best state so far.]", loads);

        string broke = await Write(gate, files, Path3, "v2");
        Assert.DoesNotContain("Error:", broke);
        Assert.Equal("v2", files.Text(Path3));
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal(0, summary.Counts.Refused);
        Assert.Equal(5, summary.Best!.Value.Failures);
    }
}
