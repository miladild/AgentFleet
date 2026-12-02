namespace AgentFleet.Tests;

public sealed partial class EditCheckGateTests : IDisposable
{
    [Fact]
    public async Task The_gate_writes_one_log_line_per_checked_edit_without_file_contents()
    {
        var files = SeededFiles();
        var log = new List<string>();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), Failing(2)).RunAsync, log: log);

        await Write(gate, files, Path3, "SECRET-CONTENT-MARKER");

        Assert.Single(log, line => line.Contains("src/shop.ts"));
        Assert.DoesNotContain(log, line => line.Contains("SECRET-CONTENT-MARKER"));
    }

    [Fact]
    public async Task An_undone_edit_keeps_the_last_checked_state_so_finish_still_puts_the_best_back()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(5), Failing(8), DoesNotLoad).RunAsync);

        await Write(gate, files, Path3, "v1");
        string refused = await Write(gate, files, Path3, "broken");
        Assert.StartsWith("Error: nothing was changed in src/shop.ts.", refused);
        Assert.Equal("v1", files.Text(Path3));

        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.Equal("v0", files.Text(Path3));
        Assert.True(summary.FinalRestored);
        Assert.Equal(5, summary.Best!.Value.Failures);
    }

    [Fact]
    public async Task An_undone_edit_after_an_unscored_edit_keeps_the_state_unknown_so_finish_does_not_restore()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), "Exit code: 1\n--- stdout ---\nsomething odd happened", DoesNotLoad).RunAsync);

        await Write(gate, files, Path3, "v1");
        string refused = await Write(gate, files, Path3, "broken");
        Assert.StartsWith("Error: nothing was changed in src/shop.ts.", refused);
        Assert.Equal("v1", files.Text(Path3));

        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.Equal("v1", files.Text(Path3));
        Assert.False(summary.FinalRestored);
    }

    [Fact]
    public async Task A_check_that_names_no_failure_leaves_the_state_unknown_so_finish_does_not_restore()
    {
        var files = SeededFiles();
        EditCheckGate gate = NewGate(files, new ScriptedCheck(Failing(3), "Exit code: 1\n--- stdout ---\nsomething odd happened").RunAsync);

        await Write(gate, files, Path3, "v1");
        EditCheckSummary summary = await gate.FinishAsync(CancellationToken.None);

        Assert.Equal("v1", files.Text(Path3));
        Assert.False(summary.FinalRestored);
        Assert.Equal(3, summary.Best!.Value.Failures);
    }
}
