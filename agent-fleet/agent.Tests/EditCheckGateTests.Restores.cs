namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public async Task A_run_that_stops_improving_is_put_back_to_its_best_state()
    {
        var files = SeededFiles();
        var check = new ScriptedCheck(Failing(7), Failing(6), Failing(8), Failing(8), Failing(8), Failing(8));
        EditCheckGate gate = NewGate(files, check.RunAsync);

        string first = await Write(gate, files, Path3, "v1");
        Assert.Equal("Wrote src/shop.ts\n[Check after this edit: 6 failing, best so far 6. This is the best state so far.]", first);

        for (int edit = 2; edit <= 4; edit++)
        {
            string reply = await Write(gate, files, Path3, $"v{edit}");
            Assert.DoesNotContain("Restored:", reply);
        }

        string restored = await Write(gate, files, Path3, "v5");

        Assert.Equal("v1", files.Text(Path3));
        Assert.Contains("Restored: the last 4 edits did not help.", restored);
        Assert.Contains("back at the best state so far (6 failing): src/shop.ts.", restored);
        Assert.Contains("Read them again before you edit them.", restored);
        Assert.EndsWith("\n[Check after this edit: 8 failing, best so far 6. The files were put back to the best state.]", restored);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal(1, summary.Counts.Restored);
        Assert.Equal(6, summary.Best!.Value.Failures);
        Assert.False(summary.FinalRestored);
        Assert.Equal("v1", files.Text(Path3));
    }

    [Fact]
    public async Task Finish_puts_the_best_state_back_when_the_last_state_is_worse()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(7), Failing(6), Failing(8)).RunAsync);

        await Write(gate, files, Path3, "v1");
        await Write(gate, files, Path3, "v2");
        Assert.Equal("v2", files.Text(Path3));

        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.Equal("v1", files.Text(Path3));
        Assert.True(summary.FinalRestored);
        Assert.Equal(0, summary.Counts.Restored);
        Assert.Equal(6, summary.Best!.Value.Failures);
    }

    [Fact]
    public async Task Finish_never_throws_and_reports_a_write_that_fails()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(7), Failing(6), Failing(8)).RunAsync);
        await Write(gate, files, Path3, "v1");
        await Write(gate, files, Path3, "v2");
        files.FailWrites = true;

        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.True(summary.Counts.FailedWrites > 0);
    }

    [Fact]
    public async Task A_run_that_passes_stops_the_round_and_says_so()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(2), Passing).RunAsync);
        Assert.False(gate.StopRequested);

        string reply = await Write(gate, files, Path3, "v1");

        Assert.True(gate.StopRequested);
        Assert.Contains("All checks pass. The fleet runs the final check now.", reply);
        Assert.StartsWith("Wrote src/shop.ts\n", reply);
        Assert.EndsWith("\n[Check after this edit: 0 failing, best so far 0. This is the best state so far.]", reply);
    }

    [Fact]
    public async Task Two_restores_in_one_attempt_stop_the_run()
    {
        var files = SeededFiles();
        var outputs = new List<string> { Failing(7), Failing(6) };
        outputs.AddRange(Enumerable.Repeat(Failing(8), 8));
        EditCheckGate gate = NewGate(files, new ScriptedCheck(outputs.ToArray()).RunAsync);

        await Write(gate, files, Path3, "v1");
        for (int edit = 2; edit <= 5; edit++) await Write(gate, files, Path3, $"v{edit}");
        Assert.False(gate.StopRequested);

        for (int edit = 6; edit <= 9; edit++) await Write(gate, files, Path3, $"v{edit}");

        Assert.True(gate.StopRequested);
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);
        Assert.Equal(2, summary.Counts.Restored);
        Assert.True(summary.Stopped);
    }
}
